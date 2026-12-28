<script setup lang="ts">
import { locale, t } from '@/i18n';
import { confirmNodeAction } from '@/utils/nodeDialog';
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import { onBeforeRouteLeave, useRoute, useRouter } from 'vue-router';
import {
  AppIcon,
  CloudUploadIcon,
  CloudDownloadIcon,
  CodeIcon,
  DeleteIcon,
  DownloadIcon,
  EarthIcon,
  FileAddIcon,
  FileIcon,
  FileImageIcon,
  ImageIcon,
  FilePasteIcon,
  FileZipIcon,
  FolderIcon,
  HomeIcon,
  LockOnIcon,
  MoreIcon,
  EllipsisIcon,
  RefreshIcon,
  RollbackIcon,
  SettingIcon,
  FileCopyIcon,
  SwapIcon,
  CloseIcon,
  SearchIcon,
  FilterIcon,
  EditIcon,
  FolderAddIcon,
  VideoIcon,
  ViewListIcon,
  ViewModuleIcon,
} from 'tdesign-icons-vue-next';
import { MessagePlugin } from 'tdesign-vue-next';
import {
  copyFiles,
  createDirectory,
  deleteFiles,
  downloadFileStream,
  getVideoStreamUrl,
  getFileContent,
  getInstanceFilesList,
  moveFiles,
  renameFile,
  saveFileContent,
} from '@/api/files';
import type { FilesListModel } from '@/api/model/files';
import { defineAsyncComponent } from 'vue';
import { getDownloadToken, getMediaToken } from '@/utils/scopedToken';
import { nodeResourceUrl } from '@/utils/nodeTarget';

const FileEditor = defineAsyncComponent(() => import('./components/FileEditor.vue'));
const FileUploader = defineAsyncComponent(() => import('./components/FileUploader.vue'));
const ImagePreview = defineAsyncComponent(() => import('./components/ImagePreview.vue'));
const VideoPreview = defineAsyncComponent(() => import('./components/VideoPreview.vue'));
const FileCompressor = defineAsyncComponent(() => import('./components/FileCompressor.vue'));
const FileDecompress = defineAsyncComponent(() => import('./components/FileDecompress.vue'));
const FilePermission = defineAsyncComponent(() => import('./components/FilePermission.vue'));
const FileOfflineDownloader = defineAsyncComponent(() => import('./components/FileOfflineDownloader.vue'));
const FileGridView = defineAsyncComponent(() => import('./components/FileGridView.vue'));

import { changeUrl } from '@/router';
import { useDynamicBreadcrumbs } from './hooks/useDynamicBreadcrumbs';

const route = useRoute();
const router = useRouter();
const instanceId = computed(() => Number(route.params.serverFilesId));


const loading = ref(false);
const fileList = ref<FilesListModel[]>([]);
const currentPath = ref('');
const selectedRowKeys = ref<string[]>([]);
const currentPage = ref(1);
const pageSize = ref(50);
const totalCount = ref(0);
const viewMode = ref<'list' | 'grid'>((localStorage.getItem('mslx_file_view_mode') as 'list' | 'grid') || 'list');
const setViewMode = (mode: 'list' | 'grid') => {
  viewMode.value = mode;
  localStorage.setItem('mslx_file_view_mode', mode);
};
const isFileDragOver = ref(false);
const fileDragCounter = ref(0);
const droppedUploadItems = ref<Array<{ file: File; path: string }>>([]);

// 屏幕响应式状态
const screenWidth = ref(window.innerWidth);
const isMobile = computed(() => screenWidth.value < 768);

// 各类弹窗状态
const showEditor = ref(false);
const showImagePreview = ref(false);
const showVideoPreview = ref(false);
const showCreateDialog = ref(false);
const showRenameDialog = ref(false);
const showBatchUploader = ref(false);
const showCompressor = ref(false);
const showDecompressor = ref(false);
const showPermissionDialog = ref(false);
const showCreateFolderDialog = ref(false);
const showOfflineDownloader = ref(false);

// 临时数据
const newFolderName = ref('');
const editorFileName = ref('');
const editorContent = ref('');
const isSaving = ref(false);
const editorSaveSuccess = ref(0);
const editorDirty = ref(false);
const previewFileName = ref('');
const previewUrl = ref('');
const videoPreviewUrl = ref('');
const newFileName = ref('');
const renameNewName = ref('');
const renameTargetObj = ref<{ name: string; fullPath: string } | null>(null);
const compressTargets = ref<string[]>([]);
const decompressTargetFile = ref('');
const permissionTargets = ref<Array<{ name: string; fullPath: string; mode: string }>>([]);

// 监听窗口大小变化
const handleResize = () => {
  screenWidth.value = window.innerWidth;
};

const isImage = (name: string) => {
  const ext = name.split('.').pop()?.toLowerCase();
  return ['png', 'jpg', 'jpeg', 'gif', 'ico', 'webp', 'bmp', 'svg'].includes(ext || '');
};

const isVideo = (name: string) => {
  const ext = name.split('.').pop()?.toLowerCase();
  return ['mp4', 'webm', 'ogg', 'mov', 'mkv', 'flv', 'avi', 'm4v', 'ts', '3gp'].includes(ext || '');
};

const isArchive = (name: string) => {
  const lower = name.toLowerCase();
  return /\.(zip|jar|rar|7z|tar|tar\.gz|tgz|tar\.xz|txz|tar\.bz2|tbz2|tar\.zst|gz|xz|bz2)$/i.test(lower);
};

const getFileIcon = (row: FilesListModel) => {
  if (row.type === 'folder') {
    const name = row.name.toLowerCase();
    if (name === 'config' || name === 'settings') return { icon: SettingIcon, color: 'var(--td-warning-color)' };
    if (name.startsWith('world') || name === 'level') return { icon: EarthIcon, color: 'var(--td-success-color)' };
    if (['plugins', 'mods', 'libraries'].includes(name)) return { icon: AppIcon, color: 'var(--td-brand-color)' };
    if (['logs', 'crash-reports', 'cache', 'temp'].includes(name))
      return { icon: FolderIcon, color: 'var(--td-gray-color-6)' };
    return { icon: FolderIcon, color: 'var(--td-brand-color)' };
  }
  const ext = row.name.split('.').pop()?.toLowerCase();
  if (['png', 'jpg', 'jpeg', 'gif', 'ico', 'webp'].includes(ext || ''))
    return { icon: FileImageIcon, color: 'var(--td-success-color)' };
  if (isVideo(row.name)) return { icon: VideoIcon, color: '#0052d9' };
  if (isArchive(row.name)) return { icon: FileZipIcon, color: '#722ed1' };
  if (['yml', 'yaml', 'json', 'properties', 'toml', 'xml', 'conf', 'sh', 'bat', 'cmd'].includes(ext || ''))
    return { icon: CodeIcon, color: 'var(--td-warning-color)' };
  if (['log', 'txt', 'md', 'lock'].includes(ext || '')) return { icon: FilePasteIcon, color: 'var(--td-gray-color-6)' };
  return { icon: FileIcon, color: 'var(--td-text-color-secondary)' };
};

const hasPermissionSupport = computed(() => {
  return fileList.value.some((item) => item.permission && item.permission !== '');
});

// 手机端只保留核心列
const columns = computed(() => {
  // 基础列配置
  const selectionCol = { colKey: 'row-select', type: 'multiple', width: isMobile.value ? 34 : 40 };
  const nameCol = { colKey: 'name', title: t('文件名'), ellipsis: true, width: 'auto' };
  const operationCol = {
    colKey: 'operation',
    title: t('操作'),
    className: 'whitespace-nowrap',
    width: isMobile.value ? 50 : 80,
    align: 'center',
    fixed: isMobile.value ? 'right' : undefined, // 手机端固定操作列在右侧
  };

  if (isMobile.value) {
    // 手机模式：只返回 勾选、文件名、操作
    return [selectionCol, nameCol, operationCol];
  }

  // PC 模式：返回完整列
  return [
    selectionCol,
    nameCol,
    { colKey: 'size', title: t('大小'), width: 100, align: 'right' },
    ...(hasPermissionSupport.value ? [{ colKey: 'permission', title: t('权限'), width: 80, align: 'center' }] : []),
    { colKey: 'lastModified', title: t('修改时间'), width: 180, align: 'center' },
    operationCol,
  ];
});

const { breadcrumbContainerRef, dynamicBreadcrumbs } = useDynamicBreadcrumbs(
  currentPath,
  isMobile,
  screenWidth,
);

const hasSelection = computed(() => selectedRowKeys.value.length > 0);

const formatSize = (size: number) => {
  if (size === 0) return '-';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let i = 0;
  while (size >= 1024 && i < units.length - 1) {
    size /= 1024;
    i++;
  }
  return `${size.toFixed(1)} ${units[i]}`;
};

const formatTime = (timeStr: string) => {
  if (!timeStr) return '-';
  return new Date(timeStr).toLocaleString(locale);
};

const fetchData = async (targetPath = currentPath.value) => {
  if (!Number.isSafeInteger(instanceId.value) || instanceId.value <= 0) {
    fileList.value = [];
    totalCount.value = 0;
    return;
  }
  loading.value = true;
  selectedRowKeys.value = [];
  try {
    const res = await getInstanceFilesList(instanceId.value, {
      path: targetPath,
      page: currentPage.value,
      pageSize: pageSize.value,
      search: searchKey.value.trim() || undefined,
      sort: sortType.value,
    });

    if (Array.isArray(res)) {
      fileList.value = res || [];
      totalCount.value = res.length;
    } else if (res && Array.isArray((res as any).items)) {
      fileList.value = (res as any).items || [];
      totalCount.value = (res as any).total ?? (res as any).items.length;
      const maxPage = Math.max(1, Math.ceil(totalCount.value / pageSize.value));
      if (currentPage.value > maxPage) {
        currentPage.value = maxPage;
        await fetchData(targetPath);
        return;
      }
    } else {
      fileList.value = [];
      totalCount.value = 0;
    }

    currentPath.value = targetPath;
  } catch (error) {
    console.error(`请求路径 [${targetPath}] 失败:`, error);
    throw error;
  } finally {
    loading.value = false;
  }
};

// ---------------- 业务逻辑 ----------------
const openPreview = async (fileName: string) => {
  if (previewUrl.value) {
    window.URL.revokeObjectURL(previewUrl.value);
    previewUrl.value = '';
  }
  const fullPath = currentPath.value ? `${currentPath.value}/${fileName}` : fileName;
  const msg = MessagePlugin.loading(t('正在加载图片...'));
  try {
    const blobData = await downloadFileStream(instanceId.value, fullPath);
    if (!(blobData instanceof Blob)) throw new Error(t('无效数据'));
    previewUrl.value = window.URL.createObjectURL(blobData);
    previewFileName.value = fileName;
    showImagePreview.value = true;
    MessagePlugin.close(msg);
  } catch {
    MessagePlugin.close(msg);
    MessagePlugin.error(t('加载失败'));
  }
};

const openVideoPreview = async (fileName: string) => {
  try {
    const fullPath = currentPath.value ? `${currentPath.value}/${fileName}` : fileName;
    const dlToken = await getDownloadToken();
    if (!dlToken) throw new Error(t('下载凭据获取失败，请重试'));
    videoPreviewUrl.value = getVideoStreamUrl(instanceId.value, fullPath, dlToken);
    previewFileName.value = fileName;
    showVideoPreview.value = true;
  } catch (error) {
    MessagePlugin.error(error instanceof Error ? error.message : t('视频预览加载失败，请重试'));
  }
};

const openEditor = async (fileName: string, isNewFile = false) => {
  if (isNewFile) {
    editorFileName.value = fileName;
    editorContent.value = '';
    showEditor.value = true;
    return;
  }
  if (isVideo(fileName)) {
    openVideoPreview(fileName);
    return;
  }
  if (isImage(fileName)) {
    openPreview(fileName);
    return;
  }
  const fullPath = currentPath.value ? `${currentPath.value}/${fileName}` : fileName;
  const msg = MessagePlugin.loading(t('正在读取文件...'));
  try {
    const content = await getFileContent(instanceId.value, fullPath);
    editorFileName.value = fileName;
    editorContent.value = content;
    showEditor.value = true;
    MessagePlugin.close(msg);
  } catch (err: any) {
    MessagePlugin.close(msg);
    MessagePlugin.error(t('读取失败: {0}', [err.message]));
  }
};

const handleOpenCreateDialog = () => {
  newFileName.value = '';
  showCreateDialog.value = true;
};
const handleConfirmCreate = () => {
  if (!newFileName.value.trim()) {
    MessagePlugin.warning(t('请输入文件名'));
    return;
  }
  showCreateDialog.value = false;
  openEditor(newFileName.value, true);
};
const handleSaveFile = async (newContent: string, closeDialog: boolean = true) => {
  isSaving.value = true;
  try {
    const fullPath = currentPath.value ? `${currentPath.value}/${editorFileName.value}` : editorFileName.value;
    await saveFileContent(instanceId.value, fullPath, newContent);
    editorSaveSuccess.value += 1;
    MessagePlugin.success(t('保存成功'));
    if (closeDialog) showEditor.value = false;
    handleRefresh();
  } catch {
    MessagePlugin.error(t('保存失败'));
  } finally {
    isSaving.value = false;
  }
};

const handleOpenCreateFolder = () => {
  newFolderName.value = '';
  showCreateFolderDialog.value = true;
};

const handleConfirmCreateFolder = async () => {
  if (!newFolderName.value.trim()) {
    MessagePlugin.warning(t('请输入文件夹名称'));
    return;
  }
  try {
    await createDirectory(instanceId.value, currentPath.value, newFolderName.value);
    MessagePlugin.success(t('文件夹创建成功'));
    showCreateFolderDialog.value = false;
    handleRefresh();
  } catch (error: any) {
    MessagePlugin.error(t('创建失败: {0}', [error.message || t('未知错误')]));
  }
};

const handleOpenRename = (row: any) => {
  renameTargetObj.value = {
    name: row.name,
    fullPath: currentPath.value ? `${currentPath.value}/${row.name}` : row.name,
  };
  renameNewName.value = row.name;
  showRenameDialog.value = true;
};
const handleConfirmRename = async () => {
  if (!renameNewName.value || !renameTargetObj.value) return;
  const newPath = currentPath.value ? `${currentPath.value}/${renameNewName.value}` : renameNewName.value;
  try {
    await renameFile(instanceId.value, renameTargetObj.value.fullPath, newPath);
    MessagePlugin.success(t('重命名成功'));
    showRenameDialog.value = false;
    handleRefresh();
  } catch {
    MessagePlugin.error(t('重命名失败'));
  }
};

const handleDelete = (row?: any) => {
  let targets: string[] = [];
  if (row) {
    targets = [row.name];
  } else {
    targets = [...selectedRowKeys.value];
  }
  if (targets.length === 0) return;

  const confirmDialog = confirmNodeAction({
    header: t('确认删除'),
    body: t('确定要永久删除这 {0} 项吗？', [targets.length]),
    theme: 'danger',
    onConfirm: async () => {
      confirmDialog.hide();

      const loadingMsg = MessagePlugin.loading(t('正在删除中...'));

      try {
        const fullPaths = targets.map((name) => (currentPath.value ? `${currentPath.value}/${name}` : name));
        await deleteFiles(instanceId.value, fullPaths);
        MessagePlugin.success(t('删除成功'));
        selectedRowKeys.value = [];
        handleRefresh();
      } catch {
        MessagePlugin.error(t('删除失败'));
      } finally {
        MessagePlugin.close(loadingMsg);
      }
    },
  });
};

const handleRowClick = (row: any, newTab = false) => {
  if (row.type === 'folder') {
    const separator = currentPath.value === '' ? '' : '/';
    const targetPath = `${currentPath.value}${separator}${row.name}`;
    if (newTab) {
      const routeUrl = router.resolve({ query: { ...route.query, path: targetPath || undefined } }).href;
      const win = window.open(routeUrl, '_blank');
      if (win) {
        win.focus();
      }
    } else {
      router.push({ query: { ...route.query, path: targetPath || undefined } });
    }
  } else if (isVideo(row.name)) {
    openVideoPreview(row.name);
  } else if (isImage(row.name)) {
    openPreview(row.name);
  } else {
    openEditor(row.name);
  }
};

const navigateTo = (path: string) => {
  router.push({ query: { ...route.query, path: path || undefined } });
};
const prepareMediaToken = async () => {
  try {
    if (!await getMediaToken()) throw new Error(t('媒体凭据获取失败'));
  } catch {
    MessagePlugin.warning(t('媒体凭据获取失败，缩略图暂不可用，请点击刷新重试'));
  }
};
const handleRefresh = () => Promise.all([fetchData(), prepareMediaToken()]);

const handleDownload = async (row?: any) => {
  let targets: string[] = [];
  if (row) {
    targets = [row.name];
  } else {
    targets = [...selectedRowKeys.value];
  }

  if (targets.length === 0) return;



  for (const name of targets) {
    if (fileList.value.find((f) => f.name === name)?.type === 'folder') {
      MessagePlugin.warning(t('暂不支持下载文件夹: {0} 请压缩后再下载！', [name]));
      continue;
    }

    const fullPath = currentPath.value ? `${currentPath.value}/${name}` : name;

    try {
      const dlToken = await getDownloadToken();
      const downloadUrl = nodeResourceUrl(`/api/files/instance/${instanceId.value}/download`, dlToken, 'download_token');
      downloadUrl.searchParams.set('path', fullPath);

      const link = document.createElement('a');
      link.href = downloadUrl.toString();
      link.style.display = 'none';
      link.download = name;

      document.body.appendChild(link);
      link.click();

      document.body.removeChild(link);
    } catch (e) {
      console.error(e);
      MessagePlugin.error(t('创建下载链接失败: {0}', [name]));
    }
  }

  // 下载动作触发后，清空选中状态
  if (!row) selectedRowKeys.value = [];
};

const handleCompress = () => {
  if (selectedRowKeys.value.length === 0) return;
  compressTargets.value = [...selectedRowKeys.value];
  showCompressor.value = true;
};
const handleCompressSuccess = () => {
  selectedRowKeys.value = [];
  handleRefresh();
};

const handleOpenDecompress = (row: any) => {
  decompressTargetFile.value = row.name;
  showDecompressor.value = true;
};
const handleDecompressSuccess = () => {
  handleRefresh();
};

const handleOpenPermission = (row?: any) => {
  permissionTargets.value = [];
  if (row) {
    permissionTargets.value.push({
      name: row.name,
      fullPath: currentPath.value ? `${currentPath.value}/${row.name}` : row.name,
      mode: row.permission || '755',
    });
  } else {
    if (selectedRowKeys.value.length === 0) return;
    selectedRowKeys.value.forEach((key) => {
      const item = fileList.value.find((f) => f.name === key);
      if (item) {
        permissionTargets.value.push({
          name: item.name,
          fullPath: currentPath.value ? `${currentPath.value}/${item.name}` : item.name,
          mode: item.permission || '755',
        });
      }
    });
  }
  showPermissionDialog.value = true;
};
const handlePermissionSuccess = () => {
  selectedRowKeys.value = [];
  handleRefresh();
};

const handleUploadSuccess = () => handleRefresh();
const handleUploaderVisibleChange = (visible: boolean) => {
  showBatchUploader.value = visible;
  if (!visible) droppedUploadItems.value = [];
};

const isFileDragEvent = (event: DragEvent) => Array.from(event.dataTransfer?.types || []).includes('Files');

const handleFileDragEnter = (event: DragEvent) => {
  if (!isFileDragEvent(event)) return;
  fileDragCounter.value += 1;
  isFileDragOver.value = true;
};

const handleFileDragLeave = (event: DragEvent) => {
  if (!isFileDragEvent(event)) return;
  fileDragCounter.value = Math.max(0, fileDragCounter.value - 1);
  isFileDragOver.value = fileDragCounter.value > 0;
};

const resetFileDragState = () => {
  fileDragCounter.value = 0;
  isFileDragOver.value = false;
};

const readAllDirectoryEntries = async (dirReader: FileSystemDirectoryReader) => {
  const entries: FileSystemEntry[] = [];
  let batch: FileSystemEntry[];
  do {
    batch = await new Promise<FileSystemEntry[]>((resolve, reject) => dirReader.readEntries(resolve, reject));
    entries.push(...batch);
  } while (batch.length > 0);
  return entries;
};

const traverseDroppedEntry = async (
  entry: FileSystemEntry,
  queue: Array<{ file: File; path: string }>,
): Promise<number> => {
  if (entry.isFile) {
    const file = await new Promise<File>((resolve, reject) => (entry as FileSystemFileEntry).file(resolve, reject));
    queue.push({ file, path: entry.fullPath.replace(/^\//, '') });
    return 0;
  }

  const entries = await readAllDirectoryEntries((entry as FileSystemDirectoryEntry).createReader());
  if (entries.length === 0) return 1;

  let emptyDirectoryCount = 0;
  for (const subEntry of entries) {
    emptyDirectoryCount += await traverseDroppedEntry(subEntry, queue);
  }
  return emptyDirectoryCount;
};

const handleFileDrop = async (event: DragEvent) => {
  resetFileDragState();
  const items = event.dataTransfer?.items;
  if (!items) return;

  const entries = Array.from(items)
    .map((item) => item.webkitGetAsEntry())
    .filter((entry): entry is FileSystemEntry => entry !== null);
  const queue: Array<{ file: File; path: string }> = [];
  let emptyDirectoryCount = 0;

  try {
    for (const entry of entries) {
      emptyDirectoryCount += await traverseDroppedEntry(entry, queue);
    }
  } catch {
    MessagePlugin.error(t('读取拖入文件失败'));
    return;
  }

  if (queue.length === 0) {
    MessagePlugin.warning(t('未发现可上传文件，空文件夹暂不支持上传'));
    return;
  }
  if (emptyDirectoryCount > 0) {
    MessagePlugin.warning(t('检测到 {0} 个空文件夹，当前上传不支持创建空目录', [emptyDirectoryCount]));
  }

  droppedUploadItems.value = queue;
  showBatchUploader.value = true;
};

// ———— 剪贴板 ——————
const clipboard = ref<string[]>([]); // 存储被复制/剪切的文件名(相对路径)
const clipboardMode = ref<'copy' | 'move'>('copy'); // 操作模式
const clipboardSourcePath = ref(''); // 记录来源路径，用于判断是否在同一目录

// 当前是否可以粘贴
const hasClipboard = computed(() => clipboard.value.length > 0);

// 粘贴按钮是否禁用
const isPasteDisabled = computed(() => {
  return currentPath.value === clipboardSourcePath.value;
});

// 处理复制
const handleCopy = () => {
  if (selectedRowKeys.value.length === 0) return;
  const paths = selectedRowKeys.value.map((name) => (currentPath.value ? `${currentPath.value}/${name}` : name));

  clipboard.value = paths;
  clipboardMode.value = 'copy';
  clipboardSourcePath.value = currentPath.value;

  selectedRowKeys.value = [];
  MessagePlugin.info(t('已复制 {0} 项，请前往目标目录粘贴', [paths.length]));
};

// 处理剪切
const handleCut = () => {
  if (selectedRowKeys.value.length === 0) return;

  const paths = selectedRowKeys.value.map((name) => (currentPath.value ? `${currentPath.value}/${name}` : name));

  clipboard.value = paths;
  clipboardMode.value = 'move';
  clipboardSourcePath.value = currentPath.value;

  selectedRowKeys.value = [];
  MessagePlugin.info(t('已剪切 {0} 项，请前往目标目录粘贴', [paths.length]));
};

// 取消粘贴
const handleCancelPaste = () => {
  clipboard.value = [];
  clipboardSourcePath.value = '';
  MessagePlugin.info(t('已取消操作'));
};

// 执行粘贴
const handlePaste = async () => {
  if (clipboard.value.length === 0) return;

  const loadingMsg = MessagePlugin.loading(t('正在粘贴中...'));
  try {
    if (clipboardMode.value === 'copy') {
      await copyFiles(instanceId.value, clipboard.value, currentPath.value);
    } else {
      await moveFiles(instanceId.value, clipboard.value, currentPath.value);
    }

    MessagePlugin.success(t('粘贴成功'));
    clipboard.value = []; // 粘贴成功后清空剪贴板
    handleRefresh(); // 刷新当前列表
  } catch (error: any) {
    MessagePlugin.error(t('粘贴失败: {0}', [error.message || t('未知错误')]));
  } finally {
    MessagePlugin.close(loadingMsg);
  }
};

// 搜索和排序
// --- 状态变量 ---
const searchKey = ref('');
const sortType = ref('name'); // 默认按名称排序

const sortOptions = [
  { label: t('名称 (A-Z)'), value: 'name' },
  { label: t('时间 (最新)'), value: 'time' },
  { label: t('大小 (从大到小)'), value: 'size' },
];

// --- 计算属性 ---
const filteredFileList = computed(() => {
  return fileList.value;
});

const paginationConfig = computed(() => ({
  current: currentPage.value,
  pageSize: pageSize.value,
  total: totalCount.value,
  pageSizeOptions: [20, 50, 100],
  showPageSize: !isMobile.value,
  showJumper: !isMobile.value,
  maxPageBtnNum: isMobile.value ? 3 : 5,
  size: 'small' as const,
}));

const handlePageChange = (pageInfo: { current: number; pageSize: number }) => {
  currentPage.value = pageInfo.current;
  pageSize.value = pageInfo.pageSize;
  selectedRowKeys.value = [];
  fetchData();
};

let searchDebounceTimer: any = null;
watch(searchKey, () => {
  if (searchDebounceTimer) clearTimeout(searchDebounceTimer);
  searchDebounceTimer = setTimeout(() => {
    currentPage.value = 1;
    fetchData();
  }, 300);
});

watch(sortType, () => {
  currentPage.value = 1;
  fetchData();
});

// —————— 生命周期 ——————

watch(
  () => route.query.path,
  async (newPathQuery) => {
    if (route.name !== 'InstanceFiles') return;

    const targetPath = (newPathQuery as string) || '';

    if (targetPath === currentPath.value && fileList.value.length > 0) return;

    try {
      currentPage.value = 1;
      searchKey.value = '';
      await fetchData(targetPath);
    } catch (err: any) {
      MessagePlugin.error(t('打开文件夹失败，请重试: {0}', [err.message || '']));
      router.replace({
        query: { ...route.query, path: currentPath.value || undefined },
      });
    }
  },
  { immediate: true },
);

onBeforeRouteLeave((to, _from, next) => {
  if (to.name === 'InstanceFiles') {
    next();
    return;
  }

  const continueLeave = () => {
    if (!to.query.path) {
      next();
      return;
    }

    const { path: _path, ...query } = to.query;
    next({ path: to.path, query, hash: to.hash, replace: true });
  };

  if (!editorDirty.value) {
    continueLeave();
    return;
  }

  const confirmDialog = confirmNodeAction({
    header: t('存在未保存的修改'),
    body: t('离开文件管理将放弃编辑器中的未保存修改，是否继续？'),
    theme: 'default',
    cancelBtn: t('取消'),
    confirmBtn: t('放弃修改'),
    onCancel: () => next(false),
    onConfirm: () => {
      confirmDialog.hide();
      showEditor.value = false;
      editorDirty.value = false;
      continueLeave();
    },
  });
});

watch(instanceId, async () => {
  if (route.name !== 'InstanceFiles') return;
  currentPath.value = '';
  currentPage.value = 1;
  searchKey.value = '';
  selectedRowKeys.value = [];
  try {
    await fetchData();
  } catch {
    MessagePlugin.error(t('加载实例根目录失败'));
  }
});
onMounted(() => {
  void prepareMediaToken();
  window.addEventListener('resize', handleResize);
});

onUnmounted(() => {
  if (searchDebounceTimer) {
    clearTimeout(searchDebounceTimer);
    searchDebounceTimer = null;
  }
  window.removeEventListener('resize', handleResize);
});
</script>

<template>
  <div class="flex flex-col mx-auto w-full min-w-0 pb-8">
    <div
      class="card-enter-anim design-card bg-[var(--td-bg-color-container)] border-y md:border border-zinc-200/60 dark:border-zinc-700/60 rounded-xl shadow-sm flex flex-col min-w-0 min-h-[calc(100vh-100px)] md:min-h-[600px] overflow-hidden"
    >
      <div
        class="sticky top-0 z-10 p-3 md:px-5 md:py-4 !bg-inherit border-b border-zinc-200/60 dark:border-zinc-800 flex flex-col items-stretch xl:flex-row xl:flex-wrap xl:items-center justify-between gap-3 md:gap-4"
      >
        <div ref="breadcrumbContainerRef" class="flex-1 min-w-0 flex items-center overflow-x-auto hide-scrollbar">
          <t-breadcrumb :max-item-width="isMobile ? '80px' : '150px'">
            <!-- 头部目录项（未折叠时为全部项；折叠时为根目录及可选一级大目录） -->
            <t-breadcrumb-item
              v-for="(crumb, index) in dynamicBreadcrumbs.headCrumbs"
              :key="crumb.path || 'root'"
              class="cursor-pointer whitespace-nowrap transition-colors hover:text-[var(--color-primary)]"
              @click="navigateTo(crumb.path)"
            >
              <template v-if="index === 0" #icon><home-icon /></template>
              {{ crumb.name }}
            </t-breadcrumb-item>

            <!-- 中间折叠项（仅在折叠时展示省略号与下拉菜单） -->
            <t-breadcrumb-item v-if="dynamicBreadcrumbs.isFolded" :is-ellipsis-item="true">
              <t-dropdown trigger="click" :min-column-number="1" :max-height="300" class="flex items-center">
                <span
                  class="flex items-center cursor-pointer transition-colors hover:text-[var(--color-primary)] text-zinc-500 dark:text-zinc-400 select-none"
                  :title="$t('展开折叠路径（共 {0} 项）', [dynamicBreadcrumbs.foldedCrumbs.length])"
                >
                  <ellipsis-icon class="!block" />
                </span>
                <template #dropdown>
                  <t-dropdown-menu class="max-h-64 overflow-y-auto">
                    <t-dropdown-item
                      v-for="item in dynamicBreadcrumbs.foldedCrumbs"
                      :key="item.path"
                      @click="navigateTo(item.path)"
                    >
                      <div class="flex items-center gap-2 max-w-[220px]" :title="item.name">
                        <folder-icon class="text-zinc-400 shrink-0 text-sm" />
                        <span class="truncate text-sm">{{ item.name }}</span>
                      </div>
                    </t-dropdown-item>
                  </t-dropdown-menu>
                </template>
              </t-dropdown>
            </t-breadcrumb-item>

            <!-- 尾部目录项（仅在折叠时展示末尾各级路径） -->
            <template v-if="dynamicBreadcrumbs.isFolded">
              <t-breadcrumb-item
                v-for="crumb in dynamicBreadcrumbs.tailCrumbs"
                :key="crumb.path"
                class="cursor-pointer whitespace-nowrap transition-colors hover:text-[var(--color-primary)]"
                @click="navigateTo(crumb.path)"
              >
                {{ crumb.name }}
              </t-breadcrumb-item>
            </template>
          </t-breadcrumb>
        </div>

        <div class="flex flex-wrap items-center gap-2 min-w-0">
          <t-input
            v-model="searchKey"
            :placeholder="$t('搜索文件...')"
            class="!rounded-lg shadow-sm"
            :style="{ width: isMobile ? '120px' : '200px' }"
            clearable
          >
            <template #prefix-icon><search-icon class="text-zinc-400" /></template>
          </t-input>

          <t-select
            v-model="sortType"
            :options="sortOptions"
            class="!rounded-lg shadow-sm"
            :style="{ width: isMobile ? '110px' : '140px' }"
            :placeholder="$t('排序')"
          >
            <template #prefixIcon><filter-icon class="text-zinc-400" /></template>
          </t-select>

          <t-radio-group
            :value="viewMode"
            variant="default-filled"
            class="!rounded-lg overflow-hidden shrink-0 shadow-sm"
            @change="(val: any) => setViewMode(val)"
          >
            <t-radio-button value="list">
              <template #default><view-list-icon /></template>
            </t-radio-button>
            <t-radio-button value="grid">
              <template #default><view-module-icon /></template>
            </t-radio-button>
          </t-radio-group>

          <t-button
            variant="outline"
            size="medium"
            class="!rounded-lg !m-0"
            @click="changeUrl(`/instance/console/${instanceId}`)"
            @auxclick.middle.prevent="changeUrl(`/instance/console/${instanceId}`, true)"
          >
            <template #icon><rollback-icon /></template>
            <span v-if="!isMobile">{{ $t('控制台') }}</span>
          </t-button>

          <t-dropdown>
            <t-button variant="outline" size="medium" class="!rounded-lg !m-0">
              <template #icon><file-add-icon /></template>
              <span v-if="!isMobile">{{ $t('新建') }}</span>
            </t-button>
            <template #dropdown>
              <t-dropdown-menu>
                <t-dropdown-item value="file" @click="handleOpenCreateDialog">
                  <file-icon class="mr-2" /> <span>{{ $t('新建文件') }}</span>
                </t-dropdown-item>
                <t-dropdown-item value="folder" @click="handleOpenCreateFolder">
                  <folder-add-icon class="mr-2" /> <span>{{ $t('新建文件夹') }}</span>
                </t-dropdown-item>
                <t-dropdown-item value="download" @click="showOfflineDownloader = true">
                  <cloud-download-icon class="mr-2" /> <span>{{ $t('离线下载') }}</span>
                </t-dropdown-item>
              </t-dropdown-menu>
            </template>
          </t-dropdown>

          <t-button theme="primary" size="medium" class="!rounded-lg shadow-sm !m-0" @click="showBatchUploader = true">
            <template #icon><cloud-upload-icon /></template>
            <span v-if="!isMobile">{{ $t('上传') }}</span>
          </t-button>

          <t-button variant="outline" size="medium" class="!rounded-lg shrink-0 !m-0" @click="handleRefresh">
            <template #icon><refresh-icon /></template>
          </t-button>
        </div>
      </div>

      <div
        class="relative flex-1 w-full bg-transparent overflow-hidden [&_.t-table]:!border-t-0 [&_.t-table\_\_header]:!border-t-0 [&_.t-table\_\_header>tr>th]:!border-t-0"
        @dragenter.prevent="handleFileDragEnter"
        @dragover.prevent
        @dragleave.prevent="handleFileDragLeave"
        @drop.prevent="handleFileDrop"
      >
        <!-- 大图标网格视图 -->
        <div v-if="viewMode === 'grid'" class="flex flex-col flex-1 h-full overflow-y-auto">
          <file-grid-view
            v-model:selected-row-keys="selectedRowKeys"
            :file-list="filteredFileList"
            :instance-id="instanceId"
            :current-path="currentPath"
            :is-mobile="isMobile"
            :has-permission-support="hasPermissionSupport"
            :loading="loading"
            @row-click="handleRowClick"
            @open-editor="openEditor"
            @open-preview="openPreview"
            @open-video-preview="openVideoPreview"
            @download="handleDownload"
            @rename="handleOpenRename"
            @delete="handleDelete"
            @compress="handleCompress"
            @decompress="handleOpenDecompress"
            @permission="handleOpenPermission"
          />
          <div
            v-if="totalCount > 0"
            class="p-3 border-t border-zinc-200/60 dark:border-zinc-800 flex justify-end shrink-0"
          >
            <t-pagination
              v-bind="paginationConfig"
              @change="handlePageChange"
            />
          </div>
        </div>

        <!-- 列表视图 -->
        <t-table
          v-else
          v-model:selected-row-keys="selectedRowKeys"
          :data="filteredFileList"
          :columns="columns as any"
          :row-key="'name'"
          :loading="loading"
          :hover="true"
          :pagination="paginationConfig"
          :disable-data-page="true"
          size="medium"
          class="custom-table"
          @page-change="handlePageChange"
        >
          <template #name="{ row }">
            <div class="flex items-center py-1.5 cursor-pointer group" @click.stop="handleRowClick(row)" @auxclick.middle.prevent.stop="handleRowClick(row, true)">
              <component
                :is="getFileIcon(row).icon"
                class="text-xl mr-2 shrink-0 transition-transform group-hover:scale-110"
                :style="{ color: getFileIcon(row).color }"
              />
              <span
                class="font-medium text-[var(--td-text-color-primary)] group-hover:text-[var(--color-primary)] transition-colors truncate max-w-[calc(100vw-140px)] md:max-w-full"
              >
                {{ row.name }}
              </span>
            </div>
          </template>

          <template #size="{ row }">
            <span class="text-[13px] font-mono text-[var(--td-text-color-secondary)]">{{ formatSize(row.size) }}</span>
          </template>

          <template #permission="{ row }">
            <t-tag
              v-if="row.permission"
              variant="light-outline"
              size="small"
              class="!font-mono !rounded !justify-center !text-center"
              >{{ row.permission }}</t-tag
            >
          </template>

          <template #lastModified="{ row }">
            <span class="text-[13px] text-[var(--td-text-color-secondary)]">{{ formatTime(row.lastModified) }}</span>
          </template>

          <template #operation="{ row }">
            <div class="op-actions" @click.stop>
              <t-dropdown :placement="isMobile ? 'bottom-right' : 'bottom'">
                <t-button
                  variant="text"
                  shape="square"
                  size="medium"
                  class="!rounded-md hover:!bg-zinc-100 dark:hover:!bg-zinc-800 transition-colors"
                >
                  <more-icon />
                </t-button>
                <template #dropdown>
                  <t-dropdown-menu>
                    <t-dropdown-item
                      v-if="isArchive(row.name) && row.type !== 'folder'"
                      value="decompress"
                      @click="handleOpenDecompress(row)"
                    >
                      <file-zip-icon class="mr-2" /> <span>{{ $t('解压') }}</span>
                    </t-dropdown-item>

                    <t-dropdown-item
                      v-if="!(row.type === 'folder' || isArchive(row.name))"
                      value="edit"
                      @click="isVideo(row.name) ? openVideoPreview(row.name) : isImage(row.name) ? openPreview(row.name) : openEditor(row.name)"
                    >
                      <video-icon v-if="isVideo(row.name)" class="mr-2" />
                      <image-icon v-else-if="isImage(row.name)" class="mr-2" />
                      <edit-icon v-else class="mr-2" />
                      <span>{{ isVideo(row.name) || isImage(row.name) ? $t('预览') : $t('编辑') }}</span>
                    </t-dropdown-item>

                    <t-dropdown-item v-if="hasPermissionSupport" value="permission" @click="handleOpenPermission(row)">
                      <lock-on-icon class="mr-2" /> <span>{{ $t('权限') }}</span>
                    </t-dropdown-item>

                    <t-dropdown-item value="download" @click="handleDownload(row)">
                      <download-icon class="mr-2" /> <span>{{ $t('下载') }}</span>
                    </t-dropdown-item>

                    <t-dropdown-item value="rename" @click="handleOpenRename(row)">
                      <edit-icon class="mr-2" /> <span>{{ $t('重命名') }}</span>
                    </t-dropdown-item>

                    <t-dropdown-item
                      value="delete"
                      class="danger-item !text-red-500 hover:!bg-red-50 dark:hover:!bg-red-500/10 transition-colors"
                      @click="handleDelete(row)"
                    >
                      <delete-icon class="mr-2" /> <span>{{ $t('删除') }}</span>
                    </t-dropdown-item>
                  </t-dropdown-menu>
                </template>
              </t-dropdown>
            </div>
          </template>

          <template #empty>
            <div class="py-16 flex flex-col items-center justify-center text-[var(--td-text-color-secondary)]">
              <file-icon size="40px" class="opacity-60 mb-3" />
              <span class="text-sm font-medium">{{ $t('暂无文件') }}</span>
            </div>
          </template>
        </t-table>
        <div
          v-if="isFileDragOver"
          class="absolute inset-0 z-20 flex flex-col items-center justify-center border-2 border-dashed border-[var(--color-primary)] bg-[var(--color-primary)]/10 pointer-events-none"
        >
          <cloud-upload-icon size="48px" class="text-[var(--color-primary)]" />
          <span class="mt-3 text-sm font-medium text-[var(--td-text-color-primary)]">{{ $t('释放以上传文件或文件夹') }}</span>
        </div>
      </div>
    </div>

    <transition name="slide-up">
      <div
        v-if="hasSelection"
        class="design-card fixed bottom-6 md:bottom-10 left-1/2 -translate-x-1/2 w-11/12 md:w-max min-w-[280px] bg-[var(--td-bg-color-container)] border border-zinc-200/60 dark:border-zinc-700/60 shadow-[0_8px_30px_rgba(0,0,0,0.12)] rounded-full px-4 py-2.5 flex justify-between items-center z-[500] gap-4"
      >
        <div class="text-sm font-medium text-zinc-700 dark:text-zinc-300 shrink-0">
          <template v-if="!isMobile">{{ $t('已选') }} </template>
          <span class="text-[var(--color-primary)] font-bold text-base mx-1">{{ selectedRowKeys.length }}</span>
          <template v-if="!isMobile">{{ $t('项') }}</template>
        </div>

        <div class="flex items-center gap-1 md:gap-1.5 overflow-x-auto hide-scrollbar">
          <t-button
            size="small"
            variant="text"
            theme="primary"
            class="!rounded-full hover:!bg-[var(--color-primary)]/10"
            @click="handleCopy()"
          >
            <template #icon><file-copy-icon /></template><span v-if="!isMobile">{{ $t('复制') }}</span>
          </t-button>

          <t-button
            size="small"
            variant="text"
            theme="primary"
            class="!rounded-full hover:!bg-[var(--color-primary)]/10"
            @click="handleCut()"
          >
            <template #icon><swap-icon /></template><span v-if="!isMobile">{{ $t('剪切') }}</span>
          </t-button>

          <t-button
            size="small"
            variant="text"
            theme="primary"
            class="!rounded-full hover:!bg-[var(--color-primary)]/10"
            @click="handleCompress()"
          >
            <template #icon><file-zip-icon /></template><span v-if="!isMobile">{{ $t('压缩') }}</span>
          </t-button>

          <t-button
            size="small"
            variant="text"
            theme="primary"
            class="!rounded-full hover:!bg-[var(--color-primary)]/10"
            @click="handleDownload()"
          >
            <template #icon><download-icon /></template><span v-if="!isMobile">{{ $t('下载') }}</span>
          </t-button>

          <t-button
            v-if="hasPermissionSupport"
            size="small"
            variant="text"
            theme="primary"
            class="!rounded-full hover:!bg-[var(--color-primary)]/10"
            @click="handleOpenPermission()"
          >
            <template #icon><lock-on-icon /></template><span v-if="!isMobile">{{ $t('权限') }}</span>
          </t-button>

          <t-button
            size="small"
            variant="text"
            theme="danger"
            class="!rounded-full hover:!bg-red-500/10"
            @click="handleDelete()"
          >
            <template #icon><delete-icon /></template><span v-if="!isMobile">{{ $t('删除') }}</span>
          </t-button>

          <div class="w-[1px] h-4 bg-zinc-200 dark:bg-zinc-700 mx-1 shrink-0"></div>
          <t-button
            size="small"
            variant="text"
            class="!rounded-full !text-zinc-500 hover:!bg-zinc-200 dark:hover:!bg-zinc-700 shrink-0"
            @click="selectedRowKeys = []"
            >{{ $t('取消') }}</t-button
          >
        </div>
      </div>

      <div
        v-else-if="hasClipboard"
        class="design-card fixed bottom-6 md:bottom-10 left-1/2 -translate-x-1/2 w-11/12 md:w-max min-w-[280px] bg-[var(--td-bg-color-container)] border-2 border-[var(--color-primary)] shadow-[0_8px_30px_rgba(0,0,0,0.12)] shadow-[var(--color-primary)]/20 rounded-full px-5 py-3 flex justify-between items-center z-[501] gap-4"
      >
        <div class="text-sm font-medium text-zinc-700 dark:text-zinc-300 shrink-0">
          <span v-if="clipboardMode === 'copy'">{{ $t('准备复制') }}</span>
          <span v-else>{{ $t('准备移动') }}</span>
          <span class="text-[var(--color-primary)] font-bold text-base mx-1">{{ clipboard.length }}</span> {{ $t('项') }}
        </div>

        <div class="flex items-center gap-2">
          <t-button theme="primary" :disabled="isPasteDisabled" class="!rounded-full shadow-sm" @click="handlePaste">
            <template #icon><file-paste-icon /></template>
            {{ $t('粘贴在此处') }}
          </t-button>

          <t-button
            variant="text"
            theme="default"
            class="!rounded-full hover:!bg-zinc-200 dark:hover:!bg-zinc-700"
            @click="handleCancelPaste"
          >
            <template #icon><close-icon /></template>
            {{ $t('取消') }}
          </t-button>
        </div>
      </div>
    </transition>

    <file-editor
      v-model:visible="showEditor"
      :file-name="editorFileName"
      :content="editorContent"
      :loading="isSaving"
      :save-success="editorSaveSuccess"
      @dirty-change="editorDirty = $event"
      @save="handleSaveFile"
    />
    <t-dialog v-model:visible="showCreateDialog" :header="$t('新建文件')" :on-confirm="handleConfirmCreate">
      <t-input v-model="newFileName" :placeholder="$t('输入文件名')" :autofocus="true" @enter="handleConfirmCreate" />
    </t-dialog>
    <t-dialog v-model:visible="showRenameDialog" :header="$t('重命名')" :on-confirm="handleConfirmRename">
      <t-input v-model="renameNewName" :placeholder="$t('输入新名称')" :autofocus="true" @enter="handleConfirmRename" />
    </t-dialog>
    <file-uploader
      :visible="showBatchUploader"
      :instance-id="instanceId"
      :current-path="currentPath"
      :initial-items="droppedUploadItems"
      :existing-top-level-names="fileList.map((item) => item.name)"
      @update:visible="handleUploaderVisibleChange"
      @success="handleUploadSuccess"
    />
    <image-preview v-model:visible="showImagePreview" :file-name="previewFileName" :image-blob-url="previewUrl" />
    <video-preview v-model:visible="showVideoPreview" :file-name="previewFileName" :video-url="videoPreviewUrl" />
    <file-compressor
      v-model:visible="showCompressor"
      :instance-id="instanceId"
      :current-path="currentPath"
      :files="compressTargets"
      @success="handleCompressSuccess"
    />
    <file-decompress
      v-model:visible="showDecompressor"
      :instance-id="instanceId"
      :current-path="currentPath"
      :file-name="decompressTargetFile"
      @success="handleDecompressSuccess"
    />
    <file-offline-downloader
      v-model:visible="showOfflineDownloader"
      :instance-id="instanceId"
      :current-path="currentPath"
      @success="handleRefresh"
    />
    <file-permission
      v-model:visible="showPermissionDialog"
      :instance-id="instanceId"
      :current-path="currentPath"
      :targets="permissionTargets"
      @success="handlePermissionSuccess"
    />
    <t-dialog v-model:visible="showCreateFolderDialog" :header="$t('新建文件夹')" :on-confirm="handleConfirmCreateFolder">
      <t-input
        v-model="newFolderName"
        :placeholder="$t('输入文件夹名称')"
        :autofocus="true"
        @enter="handleConfirmCreateFolder"
      />
    </t-dialog>
  </div>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";

.hide-scrollbar {
  scrollbar-width: none;
  -ms-overflow-style: none;
  &::-webkit-scrollbar {
    display: none;
  }
}

/* === 面包屑 Light 样式污染修复 === */
:deep(.t-breadcrumb__item.light) {
  background-color: transparent !important;
  color: unset !important;
}

/* ================= 卡片整体进场动画 ================= */
.card-enter-anim {
  animation: slideUpFade 0.4s cubic-bezier(0.2, 0.8, 0.2, 1) backwards;
}

@keyframes slideUpFade {
  from {
    opacity: 0;
    transform: translateY(16px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}

/* ================= 悬浮条进出动画 ================= */
.slide-up-enter-active,
.slide-up-leave-active {
  transition:
    transform 0.3s cubic-bezier(0.34, 1.56, 0.64, 1),
    opacity 0.3s ease;
}
.slide-up-enter-from,
.slide-up-leave-to {
  transform: translate(-50%, 100%);
  opacity: 0;
}

/* ================= 文件列雅瀑布流进场 ================= */
@keyframes tableRowSlideUp {
  from {
    opacity: 0;
    transform: translateY(12px) translateZ(0);
  }
  to {
    opacity: 1;
    transform: translateY(0) translateZ(0);
  }
}

:deep(.t-table tbody tr) {
  animation: tableRowSlideUp 0.35s cubic-bezier(0.2, 0.8, 0.2, 1) backwards;
  content-visibility: auto;
  contain-intrinsic-size: auto 150px;
}

/* 首屏的 15 行应用错落延迟 */
.generate-row-delays(@n, @i: 1) when (@i =< @n) {
  :deep(.t-table tbody tr:nth-child(@{i})) {
    animation-delay: (@i * 0.025s);
  }
  .generate-row-delays(@n, (@i + 1));
}
.generate-row-delays(15);

:deep(.t-table tbody tr:nth-child(n + 16)) {
  animation-delay: 0.35s;
}
</style>
