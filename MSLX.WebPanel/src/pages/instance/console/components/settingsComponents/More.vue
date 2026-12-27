<script setup lang="ts">
import { t } from '@/i18n';
import { computed, onMounted, ref } from 'vue';
import { useInstanceSettingsTarget } from '../instanceSettingsTarget';
import { MessagePlugin } from 'tdesign-vue-next';
import { ImageIcon, RefreshIcon, UploadIcon } from 'tdesign-icons-vue-next';
import { downloadFileStream, finishUpload, initUpload, saveUploadedFile, uploadChunk } from '@/api/files';
import BedrockAutoUpdater from './MoreComponents/BedrockAutoUpdater.vue';
import { getInstanceInfo, exportInstancePack } from '@/api/instance';
import { InstanceInfoModel } from '@/api/model/instance';
import PluginSlot from '@/components/PluginSlot.vue';
import { useTaskStore } from '@/store';

const { instanceId, isCurrent, nodeId } = useInstanceSettingsTarget();

// --- 状态管理 ---
const loading = ref(false);
const errorMsg = ref('');
const currentIconUrl = ref<string | null>(null);

// --- 裁剪器相关状态 ---
const fileInput = ref<HTMLInputElement | null>(null);
const showCropDialog = ref(false);
const localImageSrc = ref('');
const sourceImageRef = ref<HTMLImageElement | null>(null);

const cropState = ref({
  x: 0,
  y: 0,
  size: 100, // 正方形尺寸
});
const cropperConfig = ref({
  imgWidth: 0,
  imgHeight: 0,
  scale: 1, // 显示比例与真实图片的比例
});

// 拖拽与缩放临时状态
let dragMode: 'move' | 'resize' | null = null;
let startX = 0;
let startY = 0;
let initialCropX = 0;
let initialCropY = 0;
let initialCropSize = 0;

const getServerDir = () => {
  const raw = (instanceInfo.value?.mcConfig?.serverPropertiesPath || 'server.properties').trim().replace(/\\/g, '/');
  const idx = raw.lastIndexOf('/');
  return idx > 0 ? raw.slice(0, idx) : '';
};

// --- 获取当前图标 ---
const fetchCurrentIcon = async () => {
  if (!isCurrent()) return;
  loading.value = true;
  errorMsg.value = '';

  try {
    if (!instanceInfo.value) {
      await fetchInstanceInfo();
      if (!isCurrent()) return;
    }
    const serverDir = getServerDir();
    const iconRelPath = serverDir ? `${serverDir}/server-icon.png` : 'server-icon.png';
    const blobData = await downloadFileStream(instanceId, iconRelPath);
    const blob = (blobData as any).data || blobData;

    if (blob instanceof Blob) {
      if (blob.size === 0 || blob.type.includes('json')) {
        // 404
        currentIconUrl.value = null;
      } else {
        if (currentIconUrl.value) URL.revokeObjectURL(currentIconUrl.value);
        currentIconUrl.value = URL.createObjectURL(blob);
      }
    } else {
      currentIconUrl.value = null;
    }
  } catch {
    currentIconUrl.value = null;
  } finally {
    loading.value = false;
  }
};

// --- 选择文件 ---
const triggerSelectFile = () => {
  if (fileInput.value) {
    fileInput.value.value = '';
    fileInput.value.click();
  }
};

const onFileSelect = (e: Event) => {
  const target = e.target as HTMLInputElement;
  const file = target.files?.[0];
  if (!file) return;

  if (!file.type.startsWith('image/')) {
    MessagePlugin.warning(t('请选择图片文件'));
    return;
  }

  const reader = new FileReader();
  reader.onload = (event) => {
    localImageSrc.value = event.target?.result as string;
    showCropDialog.value = true;
  };
  reader.readAsDataURL(file);
};

// --- 裁剪器逻辑 ---
const initCropBox = () => {
  if (!sourceImageRef.value) return;
  const img = sourceImageRef.value;

  cropperConfig.value.imgWidth = img.clientWidth;
  cropperConfig.value.imgHeight = img.clientHeight;
  cropperConfig.value.scale = img.naturalWidth / img.clientWidth;

  const minSide = Math.min(img.clientWidth, img.clientHeight);
  const size = Math.floor(minSide * 1);
  cropState.value = {
    size,
    x: (img.clientWidth - size) / 2,
    y: (img.clientHeight - size) / 2,
  };
};

const startDrag = (e: MouseEvent, mode: 'move' | 'resize') => {
  e.preventDefault();
  dragMode = mode;
  startX = e.clientX;
  startY = e.clientY;
  initialCropX = cropState.value.x;
  initialCropY = cropState.value.y;
  initialCropSize = cropState.value.size;

  window.addEventListener('mousemove', handleDrag);
  window.addEventListener('mouseup', stopDrag);
};

const handleDrag = (e: MouseEvent) => {
  if (!dragMode) return;

  const dx = e.clientX - startX;
  const dy = e.clientY - startY;

  if (dragMode === 'move') {
    const newX = initialCropX + dx;
    const newY = initialCropY + dy;

    // 边界检测
    const maxX = cropperConfig.value.imgWidth - cropState.value.size;
    const maxY = cropperConfig.value.imgHeight - cropState.value.size;

    cropState.value.x = Math.max(0, Math.min(newX, maxX));
    cropState.value.y = Math.max(0, Math.min(newY, maxY));
  } else if (dragMode === 'resize') {
    // 缩放时保持正方形
    const dSize = Math.max(dx, dy);
    let newSize = initialCropSize + dSize;

    // 限制最小尺寸
    if (newSize < 20) newSize = 20;

    // 限制最大尺寸
    const maxAllowableSize = Math.min(
      cropperConfig.value.imgWidth - cropState.value.x,
      cropperConfig.value.imgHeight - cropState.value.y,
    );

    cropState.value.size = Math.min(newSize, maxAllowableSize);
  }
};

const stopDrag = () => {
  dragMode = null;
  window.removeEventListener('mousemove', handleDrag);
  window.removeEventListener('mouseup', stopDrag);
};

// --- 生成图片并上传 ---
const confirmCropAndUpload = async () => {
  if (!sourceImageRef.value) return;

  loading.value = true;

  try {
    const canvas = document.createElement('canvas');
    canvas.width = 64;
    canvas.height = 64;
    const ctx = canvas.getContext('2d');
    if (!ctx) throw new Error(t('无法初始化 Canvas'));

    const img = sourceImageRef.value;
    const scale = cropperConfig.value.scale;

    // 计算真实图片上的裁剪坐标和尺寸
    const sourceX = cropState.value.x * scale;
    const sourceY = cropState.value.y * scale;
    const sourceSize = cropState.value.size * scale;

    ctx.drawImage(img, sourceX, sourceY, sourceSize, sourceSize, 0, 0, 64, 64);

    // 导出为 Blob
    const blob = await new Promise<Blob>((resolve, reject) => {
      canvas.toBlob((b) => {
        if (b) resolve(b);
        else reject(new Error(t('生成图片失败')));
      }, 'image/png');
    });

    // 开始上传流程
    if (!isCurrent()) return;
    const initRes = await initUpload(nodeId);
    const uploadId = (initRes as any).uploadId || (initRes as any).data?.uploadId;
    if (!uploadId) throw new Error(t('初始化上传失败：未获取到 uploadId'));

    await uploadChunk(uploadId, 0, blob);
    await finishUpload(uploadId, 1);

    //  server-icon.png
    if (!isCurrent()) return;
    await saveUploadedFile(instanceId, uploadId, 'server-icon.png', getServerDir());

    MessagePlugin.success(t('服务器图标已成功更新！'));
    showCropDialog.value = false;

    // 重新拉取以预览新图标
    await fetchCurrentIcon();
  } catch (e: any) {
    MessagePlugin.error(e.message || t('上传失败，请重试'));
  } finally {
    loading.value = false;
  }
};

// 基岩版更新相关
const instanceInfo = ref<InstanceInfoModel | null>(null);
const showBedrockUpdater = ref(false);
const taskStore = useTaskStore();
const fetchInstanceInfo = async () => {
  if (!isCurrent()) return;
  try {
    instanceInfo.value = await getInstanceInfo(instanceId);
  } catch (e) {
    console.error('获取实例信息失败', e);
  }
};

const handleOpenBedrockUpdater = () => {
  if (instanceInfo.value?.status !== 0) {
    MessagePlugin.warning(t('实例正在运行中，请先关闭服务器后再进行更新操作！'));
    return;
  }
  showBedrockUpdater.value = true;
};

// --- 导出服务端 ---
const showExportDialog = ref(false);
const exportOptions = ref({
  world: true,
  logs: false,
  plugins: true,
  mods: true,
  config: true,
  crashReports: false,
  versions: false,
});
const isExporting = ref(false);

const handleExport = async () => {
  if (!isCurrent()) return;
  const excludes = [];
  if (!exportOptions.value.world) excludes.push('world');
  if (!exportOptions.value.logs) excludes.push('logs');
  if (!exportOptions.value.plugins) excludes.push('plugins');
  if (!exportOptions.value.mods) excludes.push('mods');
  if (!exportOptions.value.config) excludes.push('config');
  if (!exportOptions.value.crashReports) excludes.push('crash-reports');
  if (!exportOptions.value.versions) excludes.push('versions');

  isExporting.value = true;
  try {
    const res = await exportInstancePack(instanceId, excludes);
    MessagePlugin.success(t('导出任务已提交，您可以在顶部栏“后台任务”中查看打包进度！'));
    showExportDialog.value = false;
    taskStore.fetchTasks();
  } catch (e: any) {
    MessagePlugin.error(t('导出失败: {0}', [e.message]));
  } finally {
    isExporting.value = false;
  }
};

// --- 生命周期 ---
onMounted(async () => {
  await fetchInstanceInfo();
  await fetchCurrentIcon();
});

</script>

<template>
  <div class="flex flex-col mx-auto w-full pb-6">
    <div v-if="errorMsg" class="mb-4">
      <t-alert
        theme="error"
        :message="errorMsg"
        closeable
        class="!rounded-xl shadow-sm border border-red-100 dark:border-red-900/50"
        @close="errorMsg = ''"
      >
        <template #operation>
          <span
            class="cursor-pointer ml-2 font-bold text-red-600 dark:text-red-400 hover:opacity-80 transition-opacity"
            @click="fetchCurrentIcon"
            >{{ $t('重试') }}</span
          >
        </template>
      </t-alert>
    </div>

    <t-loading :loading="loading" show-overlay>
      <div
        class="flex items-center gap-2 mt-5 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
      >
        <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
        <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('外观设置') }}</h2>
      </div>

      <div class="flex flex-col md:flex-row md:items-center justify-between py-4 gap-4">
        <div class="flex-1 md:pr-8">
          <div class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('服务器图标') }}</div>
          <div class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 leading-relaxed">
            {{ $t('上传自定义的 JPG / PNG 图片替换现有的 server-icon.png。') }}<br />
            {{ $t('系统将提供可视化裁剪工具，并自动帮您转换为标准的 64x64 服务器图标文件。') }}
          </div>
        </div>

        <div class="flex items-center gap-4 shrink-0 w-full md:w-auto mt-2 md:mt-0">
          <input ref="fileInput" type="file" accept="image/png, image/jpeg" class="hidden" @change="onFileSelect" />

          <div
            class="w-[72px] h-[72px] shrink-0 border border-dashed border-zinc-300 dark:border-zinc-700 rounded-xl flex justify-center items-center bg-zinc-50 dark:bg-zinc-900/50 overflow-hidden shadow-inner"
          >
            <template v-if="currentIconUrl">
              <img
                :src="currentIconUrl"
                alt="Server Icon"
                class="w-16 h-16 rounded shadow-sm [image-rendering:pixelated]"
              />
            </template>
            <template v-else>
              <div class="flex flex-col items-center text-[var(--td-text-color-secondary)] gap-1 opacity-80">
                <image-icon size="20px" />
                <span class="text-[10px] font-medium tracking-widest">{{ $t('暂无') }}</span>
              </div>
            </template>
          </div>

          <div class="flex flex-col gap-2 flex-1 md:flex-none md:w-[140px]">
            <t-button theme="primary" block class="!rounded-lg shadow-sm !m-0" @click="triggerSelectFile">
              <template #icon><upload-icon /></template> {{ $t('选择新图标') }}
            </t-button>
            <t-button
              variant="outline"
              block
              class="!rounded-lg !bg-zinc-50 dark:!bg-zinc-800/50 !border-zinc-200 dark:!border-zinc-700 hover:!bg-zinc-100 dark:hover:!bg-zinc-800 !text-zinc-700 dark:!text-zinc-300 transition-colors !m-0"
              @click="fetchCurrentIcon"
            >
              <template #icon><refresh-icon /></template> {{ $t('刷新图标') }}
            </t-button>
          </div>
        </div>
      </div>
    </t-loading>

    <div class="flex flex-col mx-auto w-full pb-6">
      <t-loading :loading="loading" show-overlay>
        <div v-if="instanceInfo?.args?.includes('bedrock_server')" class="mt-8">
          <div
            class="flex items-center gap-2 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
          >
            <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
            <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('基岩版管理') }}</h2>
          </div>

          <div class="flex flex-col md:flex-row md:items-center justify-between py-4 gap-4">
            <div class="flex-1 md:pr-8">
              <div class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('服务端自动更新') }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 leading-relaxed">
                {{ $t('全自动下载官方最新版并覆盖更新当前文件。') }}<br />
                {{ $t('强烈建议在更新前备份数据（如') }}<code class="mx-1 px-1 bg-zinc-100 dark:bg-zinc-800 rounded">worlds</code
                >{{ $t('目录）。') }}
              </div>
            </div>

            <div class="flex items-center gap-4 shrink-0 w-full md:w-auto mt-2 md:mt-0">
              <t-button theme="primary" class="!rounded-lg shadow-sm" @click="handleOpenBedrockUpdater">
                {{ $t('获取并自动更新') }}
              </t-button>
            </div>
          </div>
        </div>
      </t-loading>

      <bedrock-auto-updater
        v-model:visible="showBedrockUpdater"
        :instance-id="instanceId"
        @success="fetchInstanceInfo"
      />

      <div class="mt-8">
        <div class="flex items-center gap-2 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60">
          <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
          <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('服务端导出') }}</h2>
        </div>
        <div class="flex flex-col md:flex-row md:items-center justify-between py-4 gap-4">
          <div class="flex-1 md:pr-8">
            <div class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('导出为整合包') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 leading-relaxed">
              {{ $t('将当前服务端及其配置打包为整合包，导出后可以直接导入其他 MSLX 面板中使用。您可以自行选择是否包含运行后生成的缓存或数据文件夹。') }}
            </div>
          </div>
          <div class="flex items-center gap-4 shrink-0 w-full md:w-auto mt-2 md:mt-0">
            <t-button theme="primary" class="!rounded-lg shadow-sm" @click="showExportDialog = true">
              {{ $t('导出服务端包') }}
            </t-button>
          </div>
        </div>
      </div>
    </div>

    <plugin-slot name="instance-setting-more" :server-id="instanceId" />

    <t-dialog
      v-model:visible="showCropDialog"
      :header="$t('裁剪服务器图标 (64x64)')"
      width="600px"
      :close-on-overlay-click="false"
      attach="body"
      @confirm="confirmCropAndUpload"
    >
      <div v-loading="loading" class="flex flex-col items-center p-5 md:p-6 bg-zinc-50/50 dark:bg-zinc-950/20">
        <p
          class="text-xs text-[var(--td-text-color-secondary)] mb-5 text-center bg-[var(--td-bg-color-container)]/80 px-4 py-2.5 rounded-lg border border-zinc-200/60 dark:border-zinc-700/60 shadow-sm backdrop-blur-md"
        >
          {{ $t('请拖动和缩放亮色方框，选择需要截取的区域。生成后将自动转为') }}
          <b class="text-zinc-700 dark:text-zinc-300">64x64</b> {{ $t('的标准尺寸。') }}
        </p>

        <div
          v-if="localImageSrc"
          class="relative max-w-full max-h-[400px] select-none cropper-bg-pattern rounded-lg overflow-hidden border border-zinc-200/80 dark:border-zinc-700/80 shadow-inner"
        >
          <img
            ref="sourceImageRef"
            :src="localImageSrc"
            class="block max-w-full max-h-[400px]"
            draggable="false"
            @load="initCropBox"
          />

          <div class="absolute inset-0 bg-black/60 pointer-events-none"></div>

          <div
            class="absolute cursor-move overflow-hidden shadow-[0_0_0_1px_rgba(0,0,0,0.5)] ring-1 ring-white/50"
            :style="{
              left: cropState.x + 'px',
              top: cropState.y + 'px',
              width: cropState.size + 'px',
              height: cropState.size + 'px',
            }"
            @mousedown="(e) => startDrag(e, 'move')"
          >
            <img
              :src="localImageSrc"
              class="absolute top-0 left-0 max-w-none pointer-events-none"
              draggable="false"
              :style="{
                width: cropperConfig.imgWidth + 'px',
                height: cropperConfig.imgHeight + 'px',
                transform: `translate(${-cropState.x}px, ${-cropState.y}px)`,
              }"
            />

            <div class="absolute inset-0 border border-dashed border-white/80 pointer-events-none"></div>

            <div
              class="absolute right-0 bottom-0 w-3 h-3 bg-[var(--color-primary)] border-2 border-white cursor-nwse-resize z-10 before:absolute before:-inset-2.5"
              @mousedown.stop="(e) => startDrag(e, 'resize')"
            ></div>
          </div>
        </div>
      </div>
    </t-dialog>

    <t-dialog
      v-model:visible="showExportDialog"
      :header="$t('导出服务端包配置')"
      width="450px"
      attach="body"
      :confirm-btn="{ content: $t('开始导出'), loading: isExporting }"
      @confirm="handleExport"
    >
      <div class="flex flex-col gap-4 p-2">
        <p class="text-sm text-[var(--td-text-color-secondary)]">
          {{ $t('请选择导出时需要包含的目录。未选中的目录将被排除在整合包之外，从而减小整合包体积。') }}
        </p>
        <div class="grid grid-cols-2 gap-4">
          <t-checkbox v-model="exportOptions.world">{{ $t('包含世界地图 (world)') }}</t-checkbox>
          <t-checkbox v-model="exportOptions.plugins">{{ $t('包含插件 (plugins)') }}</t-checkbox>
          <t-checkbox v-model="exportOptions.mods">{{ $t('包含模组 (mods)') }}</t-checkbox>
          <t-checkbox v-model="exportOptions.config">{{ $t('包含配置文件 (config)') }}</t-checkbox>
          <t-checkbox v-model="exportOptions.logs">{{ $t('包含日志 (logs)') }}</t-checkbox>
          <t-checkbox v-model="exportOptions.crashReports">{{ $t('包含崩溃报告 (crash-reports)') }}</t-checkbox>
          <t-checkbox v-model="exportOptions.versions">{{ $t('包含核心版本库 (versions)') }}</t-checkbox>
        </div>
        <p class="text-[12px] text-amber-600 mt-2">
          {{ $t('注意: 导出任务会在后台运行，生成后的压缩包会自动保存在该实例的') }} <code>mslx-packs</code> {{ $t('目录中。') }}
        </p>
      </div>
    </t-dialog>
  </div>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";

/* === 裁剪器专用的透明棋盘 === */
.cropper-bg-pattern {
  background-image: repeating-conic-gradient(#e4e4e7 0% 25%, transparent 0% 50%);
  background-size: 20px 20px;
  background-color: #f4f4f5;
}

:global(html[theme-mode='dark']) .cropper-bg-pattern,
:global(html.dark) .cropper-bg-pattern {
  background-image: repeating-conic-gradient(#3f3f46 0% 25%, transparent 0% 50%);
  background-color: #27272a;
}
</style>
