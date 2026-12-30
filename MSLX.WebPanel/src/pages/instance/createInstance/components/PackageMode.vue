<script setup lang="ts">
import { locale, t } from '@/i18n';
import { onUnmounted, ref, watch, onMounted, computed, nextTick } from 'vue';
import { type FormRules, MessagePlugin } from 'tdesign-vue-next';
import { HubConnection, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { useUserStore } from '@/store';
import { getHubUrl, getHubOptions } from '@/utils/hub';
import { FolderOpenIcon } from 'tdesign-icons-vue-next';

import ServerCoreSelector from './ServerCoreSelector.vue';
import HostFileSelector from './HostFileSelector.vue';
import { getJavaVersionList } from '@/api/mslapi/java';
import { getServerCoreDownloadInfo, getServerCoreGameVersion } from '@/api/mslapi/serverCore';
import { getLocalJavaList } from '@/api/localJava';
import { postCreateInstanceQuickMode, cancelCreationWithConfirm } from '@/api/instance';
import { deleteUpload, checkPackageJarList } from '@/api/files';
import { CreateInstanceQucikModeModel } from '@/api/model/instance';
import { changeUrl } from '@/router';
import { useRoute } from 'vue-router';
import { useInstanceListStore } from '@/store/modules/instance';
import { UploadCanceledError, useFileUpload } from '@/hooks/useFileUpload';
import { parseMcVersion, getRecommendedJava } from './javaRecommendation';
import DockerImageSelector from '@/components/docker-image-selector/index.vue';
import {
  readCreateInstanceDraft,
  removeCreateInstanceDraft,
  saveCreateInstanceDraft,
} from '../createInstanceDraft';

const route = useRoute();

const {
  isUploading,
  uploadProgress,
  uploadedFileName,
  uploadedFileSize,
  startUpload,
  cancelUpload,
  restorePendingUpload,
  removeUploadData,
} = useFileUpload();

const {
  isUploading: isCoreUploading,
  uploadProgress: coreUploadProgress,
  uploadedFileName: uploadedCoreFileName,
  uploadedFileSize: uploadedCoreFileSize,
  startUpload: startCoreUpload,
  removeUploadData: removeCoreUploadData,
} = useFileUpload();

const cancelCurrentUpload = async () => {
  await cancelUpload();
  MessagePlugin.info(t('已取消当前上传，可以重新选择文件'));
};

// 状态管理
const userStore = useUserStore();
const formRef = ref(null);

const instanceListStore = useInstanceListStore();

const currentStep = ref(0);
const restoringDraft = ref(true);
const isSubmitting = ref(false);

const showHostFileSelector = ref(false);

const isCreating = ref(false);
const isSuccess = ref(false);
const isFailed = ref(false);
const progress = ref(0); // SignalR 创建进度
const statusMessages = ref<{ time: string; message: string; progress: number | null }[]>([]);
const hubConnection = ref<HubConnection | null>(null);
const createdServerId = ref<string | null>(null);
const logContainerRef = ref<HTMLDivElement | null>(null); // 日志容器dom

// 整合包导入方式
const packageSourceType = ref('upload'); // 'upload' | 'localPath'

// 核心选择相关状态
const downloadType = ref('online'); // 'online' | 'manual' (仅在未检测到Jar时使用)
const showCoreSelector = ref(false);

// 整合包检测相关状态
const detectedJars = ref<string[]>([]);
const isCheckingPackage = ref(false);
const detectedRoot = ref('');
const packageFormat = ref<'zip' | 'mrpack' | ''>('');
const detectedScripts = ref<string[]>([]);
const selectedScript = ref('');
const useScriptMode = ref(false);

// Input DOM 引用
const uploadInputRef = ref<HTMLInputElement | null>(null);
const coreUploadInputRef = ref<HTMLInputElement | null>(null);

// Java 选择相关状态
const javaType = ref('online');
const javaVersions = ref<{ label: string; value: string }[]>([]);
const localJavaVersions = ref<{ label: string; value: string }[]>([]);
const localJavaVersionsRaw = ref<any[]>([]);
const selectedJavaVersion = ref('');
const customJavaPath = ref('');
const onlineGameVersion = ref('');

const detectedGameVersion = computed(() => {
  if (detectedJars.value.length === 0 && downloadType.value === 'online') {
    return onlineGameVersion.value;
  }
  return parseMcVersion(formData.value.core);
});

const metadataJavaVersion = ref<string | null>(null);

const recommendedJavaVersion = computed(() => {
  if (metadataJavaVersion.value) return metadataJavaVersion.value;
  const version = detectedGameVersion.value;
  if (!version) return null;
  const rec = getRecommendedJava(version);
  return rec ? String(rec) : null;
});

const javaVersionsWithOptions = computed(() => {
  return javaVersions.value.map((v) => {
    const isRec = recommendedJavaVersion.value && v.value === recommendedJavaVersion.value;
    return {
      ...v,
      label: isRec ? t('{0} (推荐)', [v.label]) : v.label,
    };
  });
});

const localJavaVersionsWithOptions = computed(() => {
  return localJavaVersions.value.map((v) => {
    if (recommendedJavaVersion.value) {
      const raw = localJavaVersionsRaw.value.find((item) => item.path === v.value);
      if (raw) {
        const vStr = String(raw.version);
        const isRec = vStr === recommendedJavaVersion.value || vStr.startsWith(recommendedJavaVersion.value + '.');
        if (isRec) {
          return {
            ...v,
            label: t('{0} (推荐)', [v.label]),
          };
        }
      }
    }
    return v;
  });
});

// 本地和在线java
const fetchJavaVersions = async (force: boolean = false) => {
  try {
    if (force) MessagePlugin.info(t('正在刷新Java版本列表...'));
    const res = await getJavaVersionList(
      userStore.userInfo.systemInfo.osType.toLowerCase().replace('os', ''),
      userStore.userInfo.systemInfo.osArchitecture.toLowerCase(),
    );
    if (res && Array.isArray(res)) {
      javaVersions.value = res.map((v) => ({ label: `Java ${v}`, value: v }));
    }
    const rawLocal = await getLocalJavaList(force);
    localJavaVersionsRaw.value = rawLocal;
    localJavaVersions.value = rawLocal.map((v) => ({
      label: `Java ${v.version}${v.is64Bit ? '' : t(' (32位)')} (${v.vendor} | ${v.path})`,
      value: v.path,
    }));
    if (force) MessagePlugin.success(t('已刷新Java版本列表'));
  } catch (e: any) {
    MessagePlugin.warning(t('获取在线Java版本失败: {0}', [e.message]));
  }
};

const initFromQuery = () => {
  if (route.query.packageUrl) {
    packageSourceType.value = 'remoteUrl';
    formData.value.packageUrl = route.query.packageUrl as string;
    if (route.query.packageName) {
      formData.value.name = route.query.packageName as string;
    }
    if (route.query.packageFormat) {
      packageFormat.value = route.query.packageFormat as any;
    }
    if (route.query.gameVersion && route.query.loader) {
      autoSelectCoreFromQuery(route.query.gameVersion as string, route.query.loader as string);
    }
  }
};

onMounted(async () => {
  fetchJavaVersions();
  restorePackageDraft();
  initFromQuery();
  restoringDraft.value = false;
  await restorePackageUpload();
});

watch(() => route.query, () => {
  initFromQuery();
}, { deep: true });

// 表单
const formData = ref(<CreateInstanceQucikModeModel>{
  name: t('新建整合包服务器'),
  path: '',
  java: '',
  core: '', // 最终确定的启动核心文件名
  coreUrl: '', // 仅当未检测到Jar且选择在线下载时使用
  coreSha256: '', // 同上
  coreFileKey: '', // 未检测到Jar且选择自行上传核心时使用
  packageFileKey: '', // 整合包 Zip 文件的 Key
  packageLocalPath: '', // 整合包本地绝对路径
  packageUrl: '', // 远程下载链接
  minM: 2048,
  maxM: 6144,
  args: '',
  dockerImage: 'MSLX://DockerImage/Java/25',
  dockerPorts: '25565:25565',
});

// 处理内存单位
const minUnit = ref('GB');
const maxUnit = ref('GB');
const unitOptions = [
  { label: 'MB', value: 'MB' },
  { label: 'GB', value: 'GB' },
];

const minMComputed = computed({
  get: () => {
    return minUnit.value === 'GB' ? formData.value.minM / 1024 : formData.value.minM;
  },
  set: (val) => {
    formData.value.minM = minUnit.value === 'GB' ? Math.round(val * 1024) : val;
  },
});

const maxMComputed = computed({
  get: () => {
    return maxUnit.value === 'GB' ? formData.value.maxM / 1024 : formData.value.maxM;
  },
  set: (val) => {
    formData.value.maxM = maxUnit.value === 'GB' ? Math.round(val * 1024) : val;
  },
});

// 监听选择java的状态变量 修改表单数据
watch(
  [javaType, selectedJavaVersion, customJavaPath, () => formData.value.dockerImage],
  ([type, ver, path, dockerImg]) => {
    if (type === 'env') formData.value.java = 'java';
    else if (type === 'custom' || type === 'local') formData.value.java = path;
    else if (type === 'online') formData.value.java = ver ? `MSLX://Java/${ver}` : '';
    else if (type === 'docker') {
      formData.value.java = dockerImg.startsWith('MSLX://') ? 'docker-java' : 'docker-custom';
    }

    if (formData.value.java) {
      formRef.value?.validate({ fields: ['java'] });
    }
  },
  { immediate: true },
);

// 处理选择本地整合包zip
const onHostFileSelected = async (absolutePath: string) => {
  formData.value.packageLocalPath = absolutePath;
  await analyzePackage('', absolutePath);
};

// docker
const dockerImageType = ref('preset');
const dockerImagePresetVersion = ref('25');

watch([javaType, dockerImageType, dockerImagePresetVersion], ([jType, type, ver]) => {
  if (jType === 'docker') {
    if (type === 'preset') {
      formData.value.dockerImage = `MSLX://DockerImage/Java/${ver}`;
    }
  }
});

const isDockerMode = computed(() => javaType.value === 'docker');

// 动态多端口放行管理器
const localPortList = ref<{ host: number; container: number; protocol: 'tcp' | 'udp' }[]>([
  { host: 25565, container: 25565, protocol: 'tcp' },
]);

const networkMode = ref<'mapped' | 'host'>('mapped');

watch(
  [localPortList, networkMode],
  ([list, mode]) => {
    if (mode === 'host') {
      formData.value.dockerPorts = '0';
    } else {
      if (list.length === 0) {
        formData.value.dockerPorts = '';
      } else {
        formData.value.dockerPorts = list
          .filter((p) => p.host > 0 && p.container > 0)
          .map((p) => `${p.host}:${p.container}/${p.protocol}`)
          .join(',');
      }
    }
  },
  { deep: true, immediate: true },
);

interface PackageCreateDraft {
  currentStep: number;
  packageSourceType: string;
  downloadType: string;
  javaType: string;
  selectedJavaVersion: string;
  customJavaPath: string;
  onlineGameVersion: string;
  detectedJars: string[];
  detectedRoot: string;
  packageFormat: 'zip' | 'mrpack' | '';
  detectedScripts: string[];
  selectedScript: string;
  useScriptMode: boolean;
  metadataJavaVersion: string | null;
  dockerImageType: string;
  dockerImagePresetVersion: string;
  localPortList: typeof localPortList.value;
  networkMode: typeof networkMode.value;
  minUnit: string;
  maxUnit: string;
  uploadedFileName: string;
  uploadedFileSize: string;
  formData: CreateInstanceQucikModeModel;
}

function restorePackageDraft() {
  try {
    const draft = readCreateInstanceDraft<PackageCreateDraft>('package');
    // 兼容此前直接写入的扁平结构，后续统一保存为 state 包裹结构。
    const state = draft?.state ?? (draft as unknown as Partial<PackageCreateDraft> | null);
    if (!state) return;

    if (state.formData) formData.value = { ...formData.value, ...state.formData };
    // 创建任务本身依赖 SignalR，刷新后无法直接恢复运行态；回到确认页保留全部配置，避免出现空白步骤。
    if (typeof state.currentStep === 'number') currentStep.value = Math.max(0, Math.min(5, state.currentStep));
    if (state.packageSourceType) packageSourceType.value = state.packageSourceType;
    if (state.downloadType) downloadType.value = state.downloadType;
    if (state.javaType) javaType.value = state.javaType;
    if (state.selectedJavaVersion) selectedJavaVersion.value = state.selectedJavaVersion;
    if (state.customJavaPath) customJavaPath.value = state.customJavaPath;
    if (state.onlineGameVersion) onlineGameVersion.value = state.onlineGameVersion;
    if (state.detectedJars) detectedJars.value = state.detectedJars;
    if (state.detectedRoot !== undefined) detectedRoot.value = state.detectedRoot;
    if (state.packageFormat) packageFormat.value = state.packageFormat;
    if (state.detectedScripts) detectedScripts.value = state.detectedScripts;
    if (state.selectedScript) selectedScript.value = state.selectedScript;
    if (typeof state.useScriptMode === 'boolean') useScriptMode.value = state.useScriptMode;
    if (state.metadataJavaVersion !== undefined) metadataJavaVersion.value = state.metadataJavaVersion;
    if (state.dockerImageType) dockerImageType.value = state.dockerImageType;
    if (state.dockerImagePresetVersion) dockerImagePresetVersion.value = state.dockerImagePresetVersion;
    if (state.localPortList) localPortList.value = state.localPortList;
    if (state.networkMode) networkMode.value = state.networkMode;
    if (state.minUnit) minUnit.value = state.minUnit;
    if (state.maxUnit) maxUnit.value = state.maxUnit;
    if (state.uploadedFileName) uploadedFileName.value = state.uploadedFileName;
    if (state.uploadedFileSize) uploadedFileSize.value = state.uploadedFileSize;
  } catch {
    removeCreateInstanceDraft('package');
  }
}

function persistPackageDraft() {
  if (restoringDraft.value) return;
  try {
    saveCreateInstanceDraft('package', {
      currentStep: currentStep.value,
      packageSourceType: packageSourceType.value,
      downloadType: downloadType.value,
      javaType: javaType.value,
      selectedJavaVersion: selectedJavaVersion.value,
      customJavaPath: customJavaPath.value,
      onlineGameVersion: onlineGameVersion.value,
      detectedJars: detectedJars.value,
      detectedRoot: detectedRoot.value,
      packageFormat: packageFormat.value,
      detectedScripts: detectedScripts.value,
      selectedScript: selectedScript.value,
      useScriptMode: useScriptMode.value,
      metadataJavaVersion: metadataJavaVersion.value,
      dockerImageType: dockerImageType.value,
      dockerImagePresetVersion: dockerImagePresetVersion.value,
      localPortList: localPortList.value,
      networkMode: networkMode.value,
      minUnit: minUnit.value,
      maxUnit: maxUnit.value,
      uploadedFileName: uploadedFileName.value,
      uploadedFileSize: uploadedFileSize.value,
      formData: { ...formData.value },
    });
  } catch {
    // 本地存储不可用时不影响上传任务本身。
  }
}

watch(
  [
    formData,
    currentStep,
    packageSourceType,
    downloadType,
    javaType,
    selectedJavaVersion,
    customJavaPath,
    onlineGameVersion,
    detectedJars,
    detectedRoot,
    packageFormat,
    detectedScripts,
    selectedScript,
    useScriptMode,
    metadataJavaVersion,
    dockerImageType,
    dockerImagePresetVersion,
    localPortList,
    networkMode,
    minUnit,
    maxUnit,
    uploadedFileName,
    uploadedFileSize,
  ],
  () => persistPackageDraft(),
  { deep: true },
);

const addPortMapping = () => {
  if (networkMode.value === 'host') {
    networkMode.value = 'mapped';
  }
  localPortList.value.push({ host: 25565, container: 25565, protocol: 'tcp' });
};

const removePortMapping = (index: number) => {
  localPortList.value.splice(index, 1);
};

const updateJavaSelectionByRecommendation = () => {
  const targetVer = recommendedJavaVersion.value || '25';

  // 在线版本
  if (javaVersions.value.length > 0) {
    const hasOnline = javaVersions.value.some((v) => v.value === targetVer);
    if (hasOnline) {
      selectedJavaVersion.value = targetVer;
    } else {
      selectedJavaVersion.value = javaVersions.value[0].value;
    }
  } else {
    selectedJavaVersion.value = targetVer;
  }

  // Docker
  dockerImagePresetVersion.value = targetVer;

  // 本地 Java
  if (localJavaVersionsRaw.value && localJavaVersionsRaw.value.length > 0) {
    const found = localJavaVersionsRaw.value.find((v) => {
      const vStr = String(v.version);
      return vStr === targetVer || vStr.startsWith(targetVer + '.');
    });
    if (found) {
      customJavaPath.value = found.path;
    } else {
      customJavaPath.value = localJavaVersionsRaw.value[0].path;
    }
  }
};

watch(
  [recommendedJavaVersion, javaVersions, localJavaVersionsRaw],
  () => {
    updateJavaSelectionByRecommendation();
  },
  { deep: true, immediate: true },
);

// 表单和步骤校验
const FORM_RULES = computed<FormRules>(() => {
  return {
    name: [{ required: true, message: t('实例名称不能为空'), trigger: 'blur' }],
    packageFileKey: [
      {
        validator: (val) => packageSourceType.value === 'localPath' || !!val,
        message: t('请上传整合包文件'),
        type: 'error',
        trigger: 'change',
      },
    ],
    packageLocalPath: [
      {
        validator: (val) => packageSourceType.value !== 'localPath' || !!val,
        message: t('请输入本机绝对路径'),
        type: 'error',
        trigger: 'blur',
      },
    ],
    packageUrl: [
      {
        validator: (val) => packageSourceType.value !== 'remoteUrl' || !!val,
        message: t('请输入远程下载链接'),
        type: 'error',
        trigger: 'blur',
      },
    ],
    core: [
      {
        validator: (val) => {
          if (useScriptMode.value || selectedScript.value) return true;
          if (detectedJars.value.length > 0) {
            if (!val) return { result: false, message: t('请选择一个启动Jar'), type: 'error' };
          } else {
            if (downloadType.value === 'online' && !formData.value.coreUrl) {
              return { result: false, message: t('请选择服务端核心'), type: 'error' };
            }
            if (downloadType.value === 'manual' && !formData.value.coreFileKey) {
              return { result: false, message: t('请上传核心文件'), type: 'error' };
            }
          }
          return true;
        },
        trigger: 'change',
      },
    ],
    coreFileKey: [
      {
        validator: (val) => {
          if (useScriptMode.value || selectedScript.value) return true;
          if (detectedJars.value.length === 0 && downloadType.value === 'manual' && !val) {
            return { result: false, message: t('请上传核心文件'), type: 'error' };
          }
          return true;
        },
        trigger: 'change',
      },
    ],
    java: [{ required: true, message: t('请配置 Java 环境'), trigger: 'change' }],
    minM: [{ required: true, min: 1, message: t('必须大于0'), trigger: 'blur' }],
    maxM: [{ required: true, min: 1, message: t('必须大于0'), trigger: 'blur' }],
    dockerPorts: [
      {
        validator: (val) => {
          if (javaType.value === 'docker' && val && val !== '0') {
            if (!/^(0|^([0-9]+:[0-9]+)(,[0-9]+:[0-9]+)*)$/.test(val)) {
              return { result: false, message: t('端口格式错误，例 \'25565:25565\' 或用逗号隔开'), type: 'error' };
            }
          }
          return true;
        },
        trigger: 'change',
      },
    ],
  };
});

const stepValidationFields = [
  ['name', 'path'],
  ['packageFileKey', 'packageLocalPath', 'packageUrl'],
  ['core', 'coreUrl', 'coreFileKey'],
  ['java'],
  ['minM', 'maxM', 'args'],
  [],
];

const prevStep = () => {
  if (currentStep.value > 0) currentStep.value -= 1;
};

const nextStep = async () => {
  if (currentStep.value === 1) {
    if (packageSourceType.value === 'upload') {
      if (!formData.value.packageFileKey) {
        MessagePlugin.warning(t('请先上传服务端整合包(Zip)'));
        return;
      }
      if (isUploading.value || isCheckingPackage.value) {
        MessagePlugin.warning(t('请等待上传或分析完成'));
        return;
      }
    } else if (packageSourceType.value === 'localPath') {
      if (!formData.value.packageLocalPath) {
        MessagePlugin.warning(t('请输入整合包绝对路径'));
        return;
      }
      if (isCheckingPackage.value) {
        MessagePlugin.warning(t('正在分析整合包，请稍后'));
        return;
      }
      await analyzePackage('', formData.value.packageLocalPath);
    } else if (packageSourceType.value === 'remoteUrl') {
      if (!formData.value.packageUrl) {
        MessagePlugin.warning(t('请输入远程下载链接'));
        return;
      }
    }
  }

  if (currentStep.value === 2) {
    if (useScriptMode.value) {
      if (!selectedScript.value) {
        MessagePlugin.warning(t('请选择一个启动脚本'));
        return;
      }
    } else if (detectedJars.value.length > 0) {
      if (!formData.value.core) {
        MessagePlugin.warning(t('请从列表中选择一个启动核心'));
        return;
      }
    } else {
      if (downloadType.value === 'online' && (!formData.value.coreUrl || !formData.value.core)) {
        MessagePlugin.warning(t('请选择一个服务端核心'));
        return;
      }
      if (downloadType.value === 'manual') {
        if (isCoreUploading.value) {
          MessagePlugin.warning(t('请等待核心文件上传完成'));
          return;
        }
        if (!formData.value.coreFileKey || !formData.value.core) {
          MessagePlugin.warning(t('请上传核心文件'));
          return;
        }
      }
    }
  }

  const validateResult = await formRef.value.validate();
  if (validateResult === true) {
    if (currentStep.value < 5) currentStep.value += 1;
    return;
  }

  const fieldsToValidate = new Set(stepValidationFields[currentStep.value]);
  const hasError = Object.keys(validateResult).some((field) => fieldsToValidate.has(field));

  if (hasError) {
    MessagePlugin.warning(t('请检查当前步骤的输入'));
  } else {
    if (currentStep.value < 5) currentStep.value += 1;
  }
};

const processSelectedPackageFile = async (file: File, fileHandle?: any, resumeRecord?: any) => {
  // 清理旧状态的云端文件
  if (formData.value.packageFileKey) {
    try {
      await deleteUpload(formData.value.packageFileKey);
    } catch (e) {
      console.error(e);
    }
  }

  // 重置核心相关的旧状态
  formData.value.core = '';
  formData.value.coreUrl = '';
  formData.value.coreSha256 = '';
  if (formData.value.coreFileKey) {
    await removeCoreUploadData().catch(() => {});
    formData.value.coreFileKey = '';
  }
  detectedJars.value = [];
  detectedRoot.value = '';
  packageFormat.value = '';

  try {
    const finalKey = await startUpload(file, { fileHandle, resumeRecord, kind: 'package' });

    formData.value.packageFileKey = finalKey;
    MessagePlugin.success(t('上传成功，正在分析整合包内容...'));

    // 立即调用分析接口
    await analyzePackage(finalKey);
  } catch (error: any) {
    if (!(error instanceof UploadCanceledError)) {
      console.error(error);
      MessagePlugin.error(t('上传失败: {0}', [error.message || t('未知错误')]));
      formData.value.packageFileKey = '';
    }
  }
};

const triggerFileSelect = async () => {
  const picker = (window as any).showOpenFilePicker;
  if (typeof picker === 'function') {
    try {
      const handles = await picker({
        multiple: false,
        types: [
          {
            description: t('整合包文件'),
            accept: {
              'application/zip': ['.zip'],
              'application/octet-stream': ['.mrpack'],
            },
          },
        ],
      });
      const handle = handles?.[0];
      if (handle) {
        await processSelectedPackageFile(await handle.getFile(), handle);
      }
      return;
    } catch (error: any) {
      if (error?.name === 'AbortError') return;
      console.warn('File System Access API 选择失败，将回退到文件输入框:', error);
    }
  }
  uploadInputRef.value?.click();
};

// 文件选择
const onFileChange = async (event: Event) => {
  const input = event.target as HTMLInputElement;
  if (!input.files || input.files.length === 0) return;
  try {
    await processSelectedPackageFile(input.files[0]);
  } finally {
    input.value = '';
  }
};

const formatUploadFileSize = (bytes: number) => {
  if (bytes === 0) return '0 B';
  const units = ['B', 'KB', 'MB', 'GB'];
  const unitIndex = Math.min(Math.floor(Math.log(bytes) / Math.log(1024)), units.length - 1);
  return `${parseFloat((bytes / 1024 ** unitIndex).toFixed(2))} ${units[unitIndex]}`;
};

const restorePackageUpload = async () => {
  if (packageSourceType.value !== 'upload') return;
  const pending = await restorePendingUpload('package');
  if (!pending) return;

  // 没有文件句柄时仍保留文件信息，用户重新选择同一文件后可继续原会话。
  uploadedFileName.value = pending.record.fileName;
  uploadedFileSize.value = formatUploadFileSize(pending.record.fileSize);

  // 刷新后回到整合包上传步骤，保留用户可以继续选择或恢复文件的入口。
  currentStep.value = 1;

  if (pending.file && !pending.permissionRequired) {
    try {
      MessagePlugin.info(t('检测到未完成的上传任务，正在恢复 {0}...', [pending.record.fileName]));
      await processSelectedPackageFile(pending.file, pending.fileHandle, pending.record);
    } catch (error) {
      console.warn('自动恢复上传任务失败:', error);
    }
    return;
  }

  MessagePlugin.info(t('检测到未完成的上传任务，请重新选择 {0} 继续上传', [pending.record.fileName]));
};

// 处理导入信息
const packMetadataRef = ref<any>(null);
const showMetadataDialog = ref(false);
const defaultPackageCore = computed(() => {
  const jars = detectedJars.value;
  const metadataCore = packMetadataRef.value?.config?.core;
  if (typeof metadataCore === 'string' && jars.includes(metadataCore)) return metadataCore;

  const forgeArgs = jars.filter((core) => core.toLowerCase().startsWith('@libraries/'));
  if (forgeArgs.length === 1) return forgeArgs[0];
  return jars.length === 1 ? jars[0] : '';
});

const applyMetadata = () => {
  const meta = packMetadataRef.value;
  if (!meta) return;

  const config = meta.config;
  if (!config) return;

  const javaVer = config.java || config.Java;
  const minM = config.minM || config.MinM;
  const maxM = config.maxM || config.MaxM;
  const args = config.args || config.Args;

  if (minM) formData.value.minM = parseInt(minM);
  if (maxM) formData.value.maxM = parseInt(maxM);
  if (args) formData.value.args = args;

  if (javaVer) {
    metadataJavaVersion.value = String(javaVer);
  }

  showMetadataDialog.value = false;
  MessagePlugin.success(t('已自动应用实例部署配置'));
};

// 从mrpack整合包获取核心来源
const getMrpackCoreName = (dependencies: Record<string, unknown> | undefined) => {
  if (!dependencies) return null;
  const dependencyNames = new Set(Object.keys(dependencies).map((key) => key.toLowerCase()));

  if (dependencyNames.has('fabric-loader')) return 'fabric';
  if (dependencyNames.has('quilt-loader')) return 'quilt';
  if (dependencyNames.has('neoforge')) return 'neoforge';
  if (dependencyNames.has('forge')) return 'forge';
  if (dependencyNames.has('minecraft')) return 'vanilla';
  return null;
};

const autoSelectMrpackCore = async (metadata: Record<string, any> | undefined) => {
  if (packageFormat.value !== 'mrpack') return false;

  const dependencies = metadata?.dependencies as Record<string, unknown> | undefined;
  const coreName = getMrpackCoreName(dependencies);
  const minecraftVersion = dependencies?.minecraft ? String(dependencies.minecraft) : '';
  if (!coreName || !minecraftVersion) return false;

  try {
    const versionInfo = await getServerCoreGameVersion(coreName);
    if (!versionInfo?.versions?.includes(minecraftVersion)) {
      throw new Error(t('{0} 不支持 Minecraft {1}', [coreName, minecraftVersion]));
    }

    const downloadInfo = await getServerCoreDownloadInfo(coreName, minecraftVersion, 'latest');
    if (!downloadInfo?.url) throw new Error(t('MSL API 未返回核心下载地址'));

    formData.value.core = `${coreName}-${minecraftVersion}.jar`;
    formData.value.coreUrl = downloadInfo.url;
    formData.value.coreSha256 = downloadInfo.sha256 || '';
    formData.value.coreFileKey = '';
    onlineGameVersion.value = minecraftVersion;
    downloadType.value = 'online';
    MessagePlugin.success(t('已根据 mrpack 依赖自动选择 {0} {1} 服务端核心', [coreName, minecraftVersion]));
    return true;
  } catch (error: any) {
    console.warn('mrpack 核心自动选择失败，将保留手动选择:', error);
    return false;
  }
};

// 从路由参数自动选择核心 (远程下载)
const autoSelectCoreFromQuery = async (gameVersion: string, loader: string) => {
  let coreName = loader.toLowerCase();
  if (coreName.includes('fabric')) coreName = 'fabric';
  else if (coreName.includes('quilt')) coreName = 'quilt';
  else if (coreName.includes('neo')) coreName = 'neoforge';
  else if (coreName.includes('forge')) coreName = 'forge';
  else if (coreName.includes('vanilla') || coreName.includes('minecraft')) coreName = 'vanilla';
  else return false;

  try {
    const versionInfo = await getServerCoreGameVersion(coreName);
    if (!versionInfo?.versions?.includes(gameVersion)) {
      throw new Error(t('{0} 不支持 Minecraft {1}', [coreName, gameVersion]));
    }

    const downloadInfo = await getServerCoreDownloadInfo(coreName, gameVersion, 'latest');
    if (!downloadInfo?.url) throw new Error(t('MSL API 未返回核心下载地址'));

    formData.value.core = `${coreName}-${gameVersion}.jar`;
    formData.value.coreUrl = downloadInfo.url;
    formData.value.coreSha256 = downloadInfo.sha256 || '';
    formData.value.coreFileKey = '';
    onlineGameVersion.value = gameVersion;
    downloadType.value = 'online';
    MessagePlugin.success(t('已根据远程链接参数自动选择 {0} {1} 服务端核心', [coreName, gameVersion]));
    return true;
  } catch (error: any) {
    console.warn('远程参数核心自动选择失败，将保留手动选择:', error);
    return false;
  }
};

// 分析包内的核心和是否存在mslx pack metadata
const analyzePackage = async (key: string, localPath?: string) => {
  isCheckingPackage.value = true;
  packMetadataRef.value = null;
  metadataJavaVersion.value = null;
  showMetadataDialog.value = false;
  try {
    const res = await checkPackageJarList(key, localPath);

    detectedJars.value = res.jars || [];
    detectedRoot.value = res.detectedRoot || '';
    packageFormat.value = res.format === 'mrpack' ? 'mrpack' : 'zip';
    detectedScripts.value = res.scripts || [];
    selectedScript.value = '';
    useScriptMode.value = false;

    if (res.metadata?.config) {
      packMetadataRef.value = res.metadata;
      showMetadataDialog.value = true;
    }

    if (detectedJars.value.length === 0 && (await autoSelectMrpackCore(res.metadata))) {
      return;
    }

    formData.value.core = defaultPackageCore.value;
    if (formData.value.core) {
      MessagePlugin.success(t('自动识别到服务端核心: {0}', [formData.value.core]));
    } else if (detectedJars.value.length > 1) {
      MessagePlugin.info(t('检测到 {0} 个服务端核心，请在下一步选择', [detectedJars.value.length]));
    } else if (detectedScripts.value.length > 0) {
      MessagePlugin.info(t('未检测到服务端核心，但发现 {0} 个启动脚本，可在下一步选择', [detectedScripts.value.length]));
    } else {
      MessagePlugin.warning(t('未检测到服务端核心，请在下一步手动配置'));
    }
  } catch (error: any) {
    MessagePlugin.error(t('整合包分析失败: {0}', [error.message]));
  } finally {
    isCheckingPackage.value = false;
  }
};

// 监听脚本模式开关
watch(useScriptMode, (val) => {
  if (val) {
    if (!selectedScript.value && detectedScripts.value.length > 0) {
      selectedScript.value = detectedScripts.value[0];
    }
  } else {
    selectedScript.value = '';
  }
});

// 选中脚本后联动：切换为自定义模式
watch(selectedScript, (script) => {
  if (script) {
    formData.value.core = 'none';
    formData.value.args = `./${script}`;
    formData.value.java = 'none';
    formData.value.coreUrl = '';
    formData.value.coreSha256 = '';
    formData.value.coreFileKey = '';
  } else if (!useScriptMode.value) {
    // 取消选择，恢复到 jar 模式默认值
    formData.value.core = defaultPackageCore.value;
    formData.value.args = '';
    formData.value.java = '';
  }
});

// 移除文件
const removeUploadedFile = async () => {
  if (formData.value.packageFileKey) {
    await removeUploadData();
    formData.value.packageFileKey = '';
    if (formData.value.coreFileKey) {
      await removeCoreUploadData().catch(() => {});
      formData.value.coreFileKey = '';
    }
    detectedJars.value = [];
    detectedScripts.value = [];
    packMetadataRef.value = null;
    metadataJavaVersion.value = null;
    selectedScript.value = '';
    useScriptMode.value = false;
    packageFormat.value = '';
    formData.value.core = '';
    MessagePlugin.success(t('文件已移除'));
  }
};

const onCoreSelected = (data: { core: string; version: string; url: string; sha256: string; filename: string }) => {
  formData.value.core = data.filename;
  formData.value.coreUrl = data.url;
  formData.value.coreSha256 = data.sha256;
  formData.value.coreFileKey = '';
  onlineGameVersion.value = data.version;
  MessagePlugin.success(t('已选择: {0} ({1})', [data.core, data.version]));
};

const handleDownloadTypeChange = (val: string | number) => {
  if (val === 'manual' && !formData.value.coreFileKey) {
    formData.value.core = '';
  } else if (val === 'online' && !formData.value.coreUrl) {
    formData.value.core = '';
  }
};

const triggerCoreFileSelect = () => {
  coreUploadInputRef.value?.click();
};

const onCoreFileChange = async (event: Event) => {
  const input = event.target as HTMLInputElement;
  if (!input.files || input.files.length === 0) return;

  if (formData.value.coreFileKey) {
    try {
      await deleteUpload(formData.value.coreFileKey);
    } catch (e) {
      console.warn('清理旧核心文件失败，可能已过期', e);
    }
  }

  const file = input.files[0];
  formData.value.core = file.name;
  formData.value.coreUrl = '';
  formData.value.coreSha256 = '';
  formData.value.coreFileKey = '';

  try {
    const finalKey = await startCoreUpload(file, { kind: 'core' });
    formData.value.coreFileKey = finalKey;
    MessagePlugin.success(t('核心文件上传成功！'));
    formRef.value?.validate({ fields: ['core', 'coreFileKey'] });
  } catch (error: any) {
    if (!(error instanceof UploadCanceledError)) {
      console.error(error);
      MessagePlugin.error(t('上传失败: {0}', [error.message || t('未知错误')]));
      formData.value.core = '';
    }
  } finally {
    input.value = '';
  }
};

const removeUploadedCoreFile = async () => {
  if (formData.value.coreFileKey) {
    await removeCoreUploadData();
    formData.value.coreFileKey = '';
    formData.value.core = '';
    MessagePlugin.success(t('核心文件已移除'));
  }
};

const isCanceling = ref(false);
const handleCancelCreation = async () => {
  if (!createdServerId.value || isCanceling.value) return;
  try {
    const cancelled = await cancelCreationWithConfirm(createdServerId.value.toString());
    if (cancelled) {
      isCanceling.value = true;
    }
  } catch (error: any) {
    MessagePlugin.error(t('取消失败: {0}', [error.message]));
  }
};

const onSubmit = async () => {
  const validateResult = await formRef.value.validate();
  if (validateResult !== true) {
    MessagePlugin.warning(t('请检查表单所有内容'));
    return;
  }

  if (javaType.value === 'docker') {
    formData.value.java = formData.value.dockerImage.startsWith('MSLX://') ? 'docker-java' : 'docker-custom';
  }

  isSubmitting.value = true;
  statusMessages.value = [];

  const apiData = {
    ...formData.value,
    path: formData.value.path || null,
    coreUrl: formData.value.coreUrl || null,
    coreSha256: formData.value.coreSha256 || null,
    coreFileKey: formData.value.coreFileKey || null,
    args: formData.value.args || null,
  };

  if (packageSourceType.value === 'upload') {
    apiData.packageLocalPath = null;
    apiData.packageUrl = null;
  }
  if (packageSourceType.value === 'localPath') {
    apiData.packageFileKey = null;
    apiData.packageUrl = null;
  }
  if (packageSourceType.value === 'remoteUrl') {
    apiData.packageFileKey = null;
    apiData.packageLocalPath = null;
  }
  if (detectedJars.value.length > 0) {
    apiData.coreUrl = null;
    apiData.coreSha256 = null;
    apiData.coreFileKey = null;
  } else {
    if (downloadType.value === 'manual') {
      apiData.coreUrl = null;
      apiData.coreSha256 = null;
    } else {
      apiData.coreFileKey = null;
    }
  }

  try {
    const response = await postCreateInstanceQuickMode(apiData);
    const serverId = response.serverId;
    if (!serverId) throw new Error(t('服务器未返回 ServerId'));

    createdServerId.value = serverId.toString();
    isCreating.value = true;
    isFailed.value = false;
    currentStep.value = 6;

    await startSignalRConnection(createdServerId.value);
  } catch (error: any) {
    MessagePlugin.error(error.message || t('创建请求失败'));
    isSubmitting.value = false;
  }
};

const startSignalRConnection = async (serverId: string) => {
  const hubUrlStr = getHubUrl('/api/hubs/creationProgressHub');

  hubConnection.value = new HubConnectionBuilder()
    .withUrl(hubUrlStr, getHubOptions(hubUrlStr))
    .configureLogging(LogLevel.Information)
    .build();

  hubConnection.value.on('StatusUpdate', (id, message, prog) => {
    if (id.toString() !== serverId) return;
    statusMessages.value.push({
      time: new Date().toLocaleTimeString(locale),
      message,
      progress: prog,
    });

    nextTick(() => {
      if (logContainerRef.value) {
        logContainerRef.value.scrollTop = logContainerRef.value.scrollHeight;
      }
    });
    if (prog !== null && prog >= 0) progress.value = prog;

    if (prog === 100) {
      MessagePlugin.success(t('服务器创建成功！'));
      removeCreateInstanceDraft('package');
      hubConnection.value?.stop();
      isCreating.value = false;
      isSuccess.value = true;
      isFailed.value = false;
      currentStep.value = 7;
      isSubmitting.value = false;
      instanceListStore.refreshInstanceList();
    } else if (prog === -1) {
      MessagePlugin.error(message || t('错误'));
      hubConnection.value?.stop();
      isCreating.value = false;
      isFailed.value = true;
      isSubmitting.value = false;
    }
  });

  try {
    await hubConnection.value.start();
    await hubConnection.value.invoke('TrackServer', serverId);
  } catch (err) {
    console.error('SignalR Error', err);
  }
};

onUnmounted(() => {
  hubConnection.value?.stop();
});

const goToHome = () => {
  isSuccess.value = false;
  isFailed.value = false;
  isCreating.value = false;
  currentStep.value = 0;
  formData.value = {
    name: t('新建整合包服务器'),
    path: '',
    java: '',
    core: '',
    coreUrl: '',
    coreSha256: '',
    coreFileKey: '',
    packageFileKey: '',
    packageLocalPath: '',
    packageUrl: '',
    minM: 2048,
    maxM: 6144,
    args: '',
  };
  detectedJars.value = [];
  detectedScripts.value = [];
  packMetadataRef.value = null;
  metadataJavaVersion.value = null;
  selectedScript.value = '';
  useScriptMode.value = false;
  packageFormat.value = '';
  downloadType.value = 'online';
  javaType.value = 'online';
  onlineGameVersion.value = '';

  removeCreateInstanceDraft('package');
  removeUploadData();
  removeCoreUploadData();
};
</script>

<template>
  <div class="mx-auto pb-6 text-[var(--td-text-color-primary)]">
    <div
      class="design-card bg-[var(--td-bg-color-container)]/80 rounded-3xl border border-[var(--td-component-border)] shadow-sm p-6 sm:p-8 transition-all duration-300 flex flex-col md:flex-row gap-8 lg:gap-12 min-h-[600px]"
    >
      <div
        class="w-full md:w-56 shrink-0 md:border-r border-dashed border-zinc-200/80 dark:border-zinc-700/60 md:pr-8 pb-4 md:pb-0 border-b md:border-b-0"
      >
        <t-steps
          layout="vertical"
          :current="currentStep"
          status="process"
          readonly
          class="custom-steps !bg-transparent !mt-2"
        >
          <t-step-item :title="$t('基本信息')" :content="$t('填写实例名称')" />
          <t-step-item :title="$t('上传整合包')" :content="$t('上传服务端 Zip 包')" />
          <t-step-item :title="$t('核心配置')" :content="$t('确认启动的服务端核心')" />
          <t-step-item :title="$t('Java 环境')" :content="$t('配置 Java 运行时')" />
          <t-step-item :title="$t('资源配置')" :content="$t('设置内存参数')" />
          <t-step-item :title="$t('确认信息')" :content="$t('核对并提交')" />
          <t-step-item :title="$t('创建实例')" :content="$t('提交并等待解压')" />
          <t-step-item :title="$t('完成')" :content="$t('查看结果')" />
        </t-steps>
      </div>

      <div class="flex-1 min-w-0 flex flex-col relative">
        <div v-if="!isCreating && !isSuccess && !isFailed" class="h-full flex flex-col">
          <t-form
            ref="formRef"
            :data="formData"
            :rules="FORM_RULES"
            label-align="top"
            class="flex-1 flex flex-col [&_.t-form__item]:!mb-6"
            @submit="onSubmit"
          >
            <div v-show="currentStep === 0" class="list-item-anim flex-1 pt-1">
              <t-form-item :label="$t('实例名称')" name="name">
                <t-input v-model="formData.name" :placeholder="$t('为你的服务器起个名字')" class="!w-full sm:!w-[28rem]" />
              </t-form-item>
              <t-form-item
                :label="$t('实例路径')"
                name="path"
                :help="
                  userStore.userInfo.systemInfo.docker
                    ? $t('您的MSLX正在运行于Docker环境内，为保数据安全，仅支持使用默认数据路径')
                    : $t('选填，留空将使用默认路径')
                "
              >
                <t-input
                  v-model="formData.path"
                  :disabled="userStore.userInfo.systemInfo.docker"
                  :placeholder="$t('例如: D:\\MyServer')"
                  class="!w-full sm:!w-[28rem] !font-mono"
                />
              </t-form-item>
            </div>

            <div v-show="currentStep === 1" class="list-item-anim flex-1 pt-1">
              <t-alert theme="info" class="!mb-6 !rounded-xl">
                <template #message
                  >{{ $t('请上传包含服务端文件的') }} <b>.zip</b> {{ $t('或') }} <b>.mrpack</b> {{ $t('压缩包，或直接填写守护进程本机上的绝对路径。') }}</template
                >
              </t-alert>

              <t-form-item :label="$t('整合包来源')" class="!mb-4">
                <t-radio-group v-model="packageSourceType" variant="default-filled">
                  <t-radio-button value="upload">{{ $t('本地上传') }}</t-radio-button>
                  <t-radio-button value="localPath">{{ $t('守护进程本机路径') }}</t-radio-button>
                  <t-radio-button value="remoteUrl">{{ $t('远程下载') }}</t-radio-button>
                </t-radio-group>
              </t-form-item>

              <t-form-item
                v-if="packageSourceType === 'upload'"
                :label="$t('上传服务端整合包 (Zip)')"
                name="packageFileKey"
                class="!mb-0"
              >
                <div class="w-full sm:w-[32rem]">
                  <input ref="uploadInputRef" accept=".zip,.mrpack" type="file" style="display: none" @change="onFileChange" />

                  <t-button
                    v-if="!isUploading && !formData.packageFileKey"
                    variant="outline"
                    class="!w-full !justify-start !pl-4 !h-10 !bg-transparent border-zinc-200 dark:border-zinc-700 hover:!border-[var(--color-primary)]"
                    @click="triggerFileSelect"
                  >
                    <template #icon><t-icon name="upload" class="opacity-70" /></template>
                    {{ $t('点击选择 Zip 文件并上传') }}
                  </t-button>

                  <div
                    v-if="isUploading"
                    class="w-full bg-transparent p-4 mt-4 rounded-lg border border-[var(--color-primary)]/40"
                  >
                    <div class="text-sm font-bold text-[var(--td-text-color-primary)] mb-2 truncate">
                      {{ $t('正在上传: {0} ({1})', [uploadedFileName, uploadedFileSize]) }}
                    </div>
                    <t-progress theme="line" :percentage="uploadProgress" :label="`${Math.round(uploadProgress)}%`" />
                    <div class="text-[11px] text-zinc-500 mt-2 text-center">{{ $t('别着急，喝杯咖啡☕️...') }}</div>
                  </div>

                  <div
                    v-if="!isUploading && isCheckingPackage"
                    class="w-full bg-transparent p-4 mt-4 rounded-lg border border-[var(--color-primary)]/40 flex items-center justify-center"
                  >
                    <t-loading :text="$t('正在分析压缩包结构...')" size="small" />
                  </div>

                  <div
                    v-if="formData.packageFileKey && !isUploading && !isCheckingPackage"
                    class="flex items-center gap-3 mt-4 p-3 bg-transparent rounded-lg border border-[var(--color-success)]/40 relative overflow-hidden group"
                  >
                    <div class="absolute left-0 top-0 bottom-0 w-1 bg-[var(--color-success)] opacity-80"></div>
                    <t-icon name="folder-zip" class="text-[var(--color-success)] text-xl shrink-0 ml-1" />
                    <div class="flex-1 min-w-0">
                      <div class="font-bold text-sm text-[var(--td-text-color-primary)] truncate">
                        {{ uploadedFileName }}
                      </div>
                      <div class="text-[11px] text-[var(--td-text-color-secondary)] truncate mt-0.5">
                        {{
                          detectedJars.length > 0
                            ? $t('发现 {0} 个服务端核心文件', [detectedJars.length])
                            : $t('未发现服务端核心文件')
                        }}
                        {{ packageFormat === 'mrpack' ? $t('| Modrinth 服务端包') : detectedRoot ? $t('| 根目录: /{0}', [detectedRoot]) : '' }}
                      </div>
                    </div>
                    <div class="flex items-center gap-1 shrink-0 opacity-0 group-hover:opacity-100 transition-opacity">
                      <t-button shape="square" variant="text" theme="primary" @click="triggerFileSelect"
                        ><t-icon name="swap"
                      /></t-button>
                      <t-button
                        shape="square"
                        variant="text"
                        theme="danger"
                        class="hover:!bg-red-500/10"
                        @click="removeUploadedFile"
                        ><t-icon name="delete"
                      /></t-button>
                    </div>
                  </div>
                </div>
              </t-form-item>

              <t-form-item
                v-if="packageSourceType === 'localPath'"
                :label="$t('本机绝对路径')"
                name="packageLocalPath"
                class="!mb-0"
                :help="$t('请确保守护进程有权限读取该路径下的文件')"
              >
                <div class="flex items-center gap-2 w-full sm:w-[32rem]">
                  <t-input
                    v-model="formData.packageLocalPath"
                    :placeholder="$t('例如: /data/mc/modpack.zip 或 modpack.mrpack')"
                    class="!font-mono !flex-1"
                    @change="
                      (val) => {
                        if (val) analyzePackage('', val as any);
                      }
                    "
                  />
                  <t-button variant="outline" @click="showHostFileSelector = true" class="shrink-0">
                    <template #icon><folder-open-icon /></template>
                    {{ $t('浏览') }}
                  </t-button>
                </div>
              </t-form-item>

              <t-form-item
                v-if="packageSourceType === 'remoteUrl'"
                :label="$t('远程下载链接')"
                name="packageUrl"
                class="!mb-0"
                :help="$t('将通过守护进程后台自动下载该整合包并完成构建')"
              >
                <div class="flex flex-col gap-2 w-full sm:w-[32rem]">
                  <t-input
                    v-model="formData.packageUrl"
                    :placeholder="$t('请输入整合包 (.zip 或 .mrpack) 直链')"
                    class="!font-mono !w-full"
                    :readonly="!!route.query.packageUrl"
                  />
                  <div class="text-xs text-[var(--td-text-color-secondary)] flex gap-2 items-center">
                    <span>{{ $t('包类型标记:') }}</span>
                    <t-tag v-if="packageFormat" theme="primary" variant="light" size="small">{{ packageFormat }}</t-tag>
                    <span v-else>{{ $t('未知') }}</span>
                  </div>
                </div>
              </t-form-item>
            </div>

            <div v-show="currentStep === 2" class="list-item-anim flex-1 pt-1">
              <!-- 常规核心选择/下载 (当开启脚本模式时置灰锁定) -->
              <div :class="{ 'opacity-40 pointer-events-none': useScriptMode }">
                <div v-if="detectedJars.length > 0">
                  <t-alert
                    theme="success"
                    class="!mb-6 !rounded-xl !bg-[var(--color-success)]/10 !border-[var(--color-success)]/20"
                  >
                    <template #message
                      >{{ $t('我们在压缩包中发现了以下服务端核心文件，请选择哪一个作为') }}<b>{{ $t('启动核心') }}</b>{{ $t('。') }}</template
                    >
                  </t-alert>

                  <t-form-item :label="$t('选择启动核心')" name="core">
                    <div class="w-full flex flex-col gap-4">
                      <t-radio-group v-model="formData.core" class="flex flex-col gap-3 w-full items-start">
                        <div v-for="jar in detectedJars" :key="jar" class="flex w-full items-center justify-start">
                          <t-radio :value="jar" class="!font-mono !text-sm">{{ jar }}</t-radio>
                        </div>
                        <div class="flex w-full items-center justify-start mt-2">
                           <t-radio value="custom_input" class="!font-mono !text-sm">{{ $t('自定义') }}</t-radio>
                        </div>
                      </t-radio-group>
                      <t-input
                        v-if="formData.core === 'custom_input' || (!detectedJars.includes(formData.core) && formData.core !== '')"
                        v-model="formData.core"
                        :placeholder="$t('输入自定义核心文件名，如 custom-server.jar')"
                        class="!w-full sm:!w-[28rem] mt-2"
                      />
                    </div>
                  </t-form-item>
                </div>

                <div v-else>
                  <t-alert theme="warning" class="!mb-6 !rounded-xl !bg-amber-500/10 !border-amber-500/20">
                    <template #message>{{ $t('在上传的包中未发现服务端核心文件。您可以选择在线下载或自行上传核心。') }}</template>
                  </t-alert>

                  <t-form-item :label="$t('补充服务端核心')" class="!mb-5">
                    <t-radio-group v-model="downloadType" variant="default-filled" @change="handleDownloadTypeChange">
                      <t-radio-button value="online">{{ $t('在线下载核心') }}</t-radio-button>
                      <t-radio-button value="manual">{{ $t('自行上传核心') }}</t-radio-button>
                    </t-radio-group>
                  </t-form-item>

                  <div class="w-full sm:w-[32rem]">
                    <div v-if="downloadType === 'online'">
                      <t-form-item :label="$t('选择服务端核心')" name="coreUrl" class="!mb-0">
                        <div class="w-full">
                          <t-button
                            variant="outline"
                            class="!w-full !justify-start !pl-4 !h-10 !bg-transparent border-zinc-200 dark:border-zinc-700 hover:!border-[var(--color-primary)]"
                            @click="showCoreSelector = true"
                          >
                            <template #icon><t-icon name="cloud-download" class="opacity-70" /></template>
                            {{ $t('打开核心库') }}
                          </t-button>

                          <div
                            v-if="formData.core"
                            class="flex items-center gap-3 mt-4 p-3 bg-transparent rounded-lg border border-[var(--color-primary)]/40 shadow-sm relative overflow-hidden group"
                          >
                            <div class="absolute left-0 top-0 bottom-0 w-1 bg-[var(--color-primary)] opacity-80"></div>
                            <t-icon
                              name="check-circle-filled"
                              class="text-[var(--color-primary)] text-xl shrink-0 ml-1"
                            />
                            <div class="flex-1 min-w-0">
                              <div class="font-bold text-sm text-[var(--td-text-color-primary)] truncate">
                                {{ formData.core }}
                              </div>
                              <div class="text-[11px] text-[var(--td-text-color-secondary)] truncate mt-0.5">
                                {{ $t('将在创建时自动下载') }}
                              </div>
                            </div>
                            <t-button
                              shape="circle"
                              variant="text"
                              theme="danger"
                              class="shrink-0 hover:!bg-red-500/10 opacity-0 group-hover:opacity-100 transition-opacity"
                              @click="
                                formData.core = '';
                                formData.coreUrl = '';
                              "
                            >
                              <t-icon name="close" />
                            </t-button>
                          </div>
                        </div>
                      </t-form-item>
                    </div>

                    <div v-if="downloadType === 'manual'" class="mt-2">
                      <t-form-item :label="$t('上传核心文件')" name="coreFileKey" class="!mb-0">
                        <div class="w-full">
                          <input
                            ref="coreUploadInputRef"
                            accept=".jar"
                            type="file"
                            style="display: none"
                            @change="onCoreFileChange"
                          />

                          <t-button
                            v-if="!isCoreUploading && !formData.coreFileKey"
                            variant="outline"
                            class="!w-full !justify-start !pl-4 !h-10 !bg-transparent border-zinc-200 dark:border-zinc-700 hover:!border-[var(--color-primary)]"
                            @click="triggerCoreFileSelect"
                          >
                            <template #icon><t-icon name="upload" class="opacity-70" /></template>
                            {{ $t('点击选择核心文件并上传 (.jar)') }}
                          </t-button>

                          <div
                            v-if="isCoreUploading"
                            class="w-full bg-transparent p-4 mt-4 rounded-lg border border-[var(--color-primary)]/40"
                          >
                            <div class="text-sm font-bold text-[var(--td-text-color-primary)] mb-2 truncate">
                              {{ $t('正在上传: {0} ({1})', [uploadedCoreFileName, uploadedCoreFileSize]) }}
                            </div>
                            <t-progress
                              theme="line"
                              :percentage="coreUploadProgress"
                              :label="`${Math.round(coreUploadProgress)}%`"
                            />
                            <div class="text-[11px] text-zinc-500 mt-2 text-center">{{ $t('别着急，喝杯茶🍵...') }}</div>
                          </div>

                          <div
                            v-if="formData.coreFileKey && !isCoreUploading"
                            class="flex items-center gap-3 mt-4 p-3 bg-transparent rounded-lg border border-[var(--color-success)]/40 relative overflow-hidden"
                          >
                            <div class="absolute left-0 top-0 bottom-0 w-1 bg-[var(--color-success)] opacity-80"></div>
                            <t-icon name="check-circle-filled" class="text-[var(--color-success)] text-xl shrink-0 ml-1" />
                            <div class="flex-1 min-w-0">
                              <div class="font-bold text-sm text-[var(--td-text-color-primary)] truncate">
                                {{ uploadedCoreFileName || formData.core }}
                              </div>
                              <div class="text-[11px] text-[var(--td-text-color-secondary)] truncate mt-0.5">
                                {{ uploadedCoreFileSize ? $t('{0} | 已上传准备就绪', [uploadedCoreFileSize]) : $t('已上传准备就绪') }}
                              </div>
                            </div>
                            <div class="flex items-center gap-1 shrink-0">
                              <t-button shape="square" variant="text" theme="primary" @click="triggerCoreFileSelect"
                                ><t-icon name="swap"
                              /></t-button>
                              <t-button shape="square" variant="text" theme="danger" @click="removeUploadedCoreFile"
                                ><t-icon name="delete"
                              /></t-button>
                            </div>
                          </div>
                        </div>
                      </t-form-item>
                    </div>
                  </div>
                </div>
              </div>

              <!-- 启动脚本切换开关及配置区（仅当检测到脚本时展示） -->
              <div v-if="detectedScripts.length > 0" class="mt-6 pt-5 border-t border-dashed border-zinc-200 dark:border-zinc-800 w-full sm:w-[32rem]">
                <div class="flex items-center justify-between gap-4 p-3.5 bg-zinc-50/60 dark:bg-zinc-800/40 rounded-xl border border-zinc-200/80 dark:border-zinc-700/60 text-left">
                  <div class="flex flex-col gap-0.5 text-left">
                    <span class="text-sm font-bold text-[var(--td-text-color-primary)] text-left">{{ $t('使用整合包自带启动脚本') }}</span>
                    <span class="text-xs text-[var(--td-text-color-secondary)] text-left">{{ $t('开启后将以自定义模式启动指定的脚本') }}</span>
                  </div>
                  <t-switch v-model="useScriptMode" size="large" class="shrink-0" />
                </div>

                <!-- 开关打开后展开脚本列表与警告提示 -->
                <div v-if="useScriptMode" class="mt-4 flex flex-col gap-3 items-start w-full text-left">
                  <t-alert theme="warning" class="!w-full !rounded-xl !bg-amber-500/10 !border-amber-500/20 text-left">
                    <template #message>
                      <div class="text-xs leading-relaxed text-left">
                        <b>{{ $t('⚠️ 自定义模式说明：') }}</b>{{ $t('使用启动脚本运行将跳过 Java 环境管理和内存参数自动配置，相关运行逻辑完全由脚本自身控制。') }}
                      </div>
                    </template>
                  </t-alert>

                  <div class="text-xs font-bold text-[var(--td-text-color-secondary)] mt-1 text-left">{{ $t('选择要运行的脚本文件:') }}</div>
                  <t-radio-group v-model="selectedScript" class="flex flex-col gap-2.5 items-start w-full text-left">
                    <t-radio v-for="s in detectedScripts" :key="s" :value="s" class="!text-sm text-left">
                      <span class="inline-flex items-center gap-2 whitespace-nowrap">
                        <span class="font-mono">{{ s }}</span>
                        <t-tag theme="warning" variant="light" size="small">{{ $t('自定义模式') }}</t-tag>
                      </span>
                    </t-radio>
                  </t-radio-group>
                </div>
              </div>
            </div>

            <div v-show="currentStep === 3" class="list-item-anim flex-1 pt-1">
              <!-- 自定义脚本模式：无需配置 Java -->
              <div v-if="useScriptMode && selectedScript">
                <t-alert theme="success" class="!mb-6 !rounded-xl">
                  <template #message>
                    {{ $t('已选择启动脚本') }} <code class="font-mono font-bold">{{ selectedScript }}</code>{{ $t('，将以') }}<b>{{ $t('自定义模式') }}</b>{{ $t('运行，无需配置 Java 环境，直接进入下一步即可。') }}
                  </template>
                </t-alert>
              </div>
              <div v-else>
              <t-alert
                v-if="recommendedJavaVersion"
                theme="success"
                :title="$t('推荐 Java 版本: Java {0}', [recommendedJavaVersion])"
                class="!mb-6 !rounded-xl"
              >
                <template #message>
                  {{ $t('检测到您的游戏版本为') }}
                  <span class="font-bold text-[var(--color-success)]">{{ detectedGameVersion }}</span
                  >{{ $t('，已为您自动选择推荐的 Java {0}。', [recommendedJavaVersion]) }}
                </template>
              </t-alert>

              <t-alert v-else theme="info" :title="$t('Java 版本选择指南')" class="!mb-6 !rounded-xl">
                <template #message>
                  <div class="flex flex-col gap-2.5 mt-2">
                    <div class="flex items-center gap-3">
                      <span
                        class="inline-flex items-center justify-center w-[140px] px-2 py-1 rounded bg-[var(--color-primary)] text-white font-bold text-xs tracking-wide shadow-sm"
                        >{{ $t('MC 26.1 - 最新版本') }}</span
                      >
                      <span
                        class="font-extrabold text-xs text-[var(--color-success)] bg-[var(--color-success)]/10 px-2.5 py-1 rounded-md border border-[var(--color-success)]/20"
                        >Java 25</span
                      >
                    </div>
                    <div class="flex items-center gap-3">
                      <span
                        class="inline-flex items-center justify-center w-[140px] px-2 py-1 rounded bg-[var(--color-primary)] text-white font-bold text-xs tracking-wide shadow-sm"
                        >MC 1.20.5 - 1.21.11</span
                      >
                      <span
                        class="font-extrabold text-xs text-[var(--color-success)] bg-[var(--color-success)]/10 px-2.5 py-1 rounded-md border border-[var(--color-success)]/20"
                        >Java 21</span
                      >
                    </div>
                    <div class="flex items-center gap-3">
                      <span
                        class="inline-flex items-center justify-center w-[140px] px-2 py-1 rounded bg-[var(--color-primary)] text-white font-bold text-xs tracking-wide shadow-sm"
                        >MC 1.18 - 1.20.4</span
                      >
                      <span
                        class="font-extrabold text-xs text-[var(--color-success)] bg-[var(--color-success)]/10 px-2.5 py-1 rounded-md border border-[var(--color-success)]/20"
                        >Java 17</span
                      >
                    </div>
                    <div class="flex items-center gap-3">
                      <span
                        class="inline-flex items-center justify-center w-[140px] px-2 py-1 rounded bg-[var(--color-primary)] text-white font-bold text-xs tracking-wide shadow-sm"
                        >MC 1.17 / 1.17.1</span
                      >
                      <span
                        class="font-extrabold text-xs text-[var(--color-success)] bg-[var(--color-success)]/10 px-2.5 py-1 rounded-md border border-[var(--color-success)]/20"
                        >Java 16</span
                      >
                    </div>
                    <div class="flex items-center gap-3">
                      <span
                        class="inline-flex items-center justify-center w-[140px] px-2 py-1 rounded bg-zinc-100 dark:bg-zinc-800 text-zinc-600 dark:text-zinc-300 border border-zinc-200 dark:border-zinc-700 font-bold text-xs tracking-wide shadow-sm"
                        >{{ $t('MC 1.13 - 更低版本') }}</span
                      >
                      <span
                        class="font-extrabold text-xs text-[var(--td-text-color-secondary)] bg-zinc-100 dark:bg-zinc-800 px-2.5 py-1 rounded-md border border-zinc-200 dark:border-zinc-700"
                        >Java 8</span
                      >
                    </div>
                    <div
                      class="text-[11px] text-[var(--td-text-color-secondary)] mt-1 flex items-center gap-1 font-medium"
                    >
                      <t-icon name="info-circle" size="14px" /> {{ $t('建议直接使用推荐版本，避免兼容性问题。') }}
                    </div>
                  </div>
                </template>
              </t-alert>

              <t-form-item :label="$t('Java 来源')" name="java" class="!mb-0">
                <div class="w-full">
                  <t-radio-group v-model="javaType" variant="default-filled" class="!mb-4">
                    <t-radio-button value="online">{{ $t('在线下载') }}</t-radio-button>
                    <t-radio-button value="local">{{ $t('本机 Java') }}</t-radio-button>
                    <t-radio-button value="env">{{ $t('环境变量') }}</t-radio-button>
                    <t-radio-button value="custom">{{ $t('自定义路径') }}</t-radio-button>
                    <t-radio-button value="docker">{{ $t('Docker 容器环境 🐳') }}</t-radio-button>
                  </t-radio-group>

                  <div v-if="javaType === 'docker'" class="w-full sm:w-[32rem] min-h-[70px] mt-2">
                    <div
                      class="list-item-anim border border-zinc-200 dark:border-zinc-800 rounded-2xl p-4 bg-zinc-50/30 dark:bg-zinc-900/10 w-full"
                    >
                      <div class="mb-4">
                        <t-radio-group v-model="dockerImageType" size="small" variant="outline">
                          <t-radio-button value="preset">{{ $t('MSLX 官方运行时镜像') }}</t-radio-button>
                          <t-radio-button value="custom">{{ $t('自定义公网镜像') }}</t-radio-button>
                        </t-radio-group>
                      </div>

                      <div v-if="dockerImageType === 'preset'">
                        <div class="flex items-center gap-3">
                          <span class="text-xs font-bold text-zinc-500 shrink-0">{{ $t('运行环境:') }}</span>
                          <t-select v-model="dockerImagePresetVersion" class="!w-48" :clearable="false">
                            <t-option
                              :label="recommendedJavaVersion === '25' ? $t('Java 25 (推荐)') : 'Java 25'"
                              value="25"
                            />
                            <t-option
                              :label="recommendedJavaVersion === '21' ? $t('Java 21 (推荐)') : 'Java 21'"
                              value="21"
                            />
                            <t-option
                              :label="recommendedJavaVersion === '17' ? $t('Java 17 (推荐)') : 'Java 17'"
                              value="17"
                            />
                            <t-option
                              :label="recommendedJavaVersion === '11' ? $t('Java 11 (推荐)') : 'Java 11'"
                              value="11"
                            />
                            <t-option :label="recommendedJavaVersion === '8' ? $t('Java 8 (推荐)') : 'Java 8'" value="8" />
                          </t-select>
                        </div>
                      </div>

                      <div v-if="dockerImageType === 'custom'">
                        <docker-image-selector
                          v-model="formData.dockerImage"
                          :placeholder="$t('输入或选择本地镜像，例如: eclipse-temurin:21-jre-jammy')"
                        />
                        <div class="text-[11px] text-amber-500 mt-2">
                          {{ $t('⚠️ 提示：使用自定义公共镜像创建时，系统将通过终端执行标准 docker pull，请确保网络通畅（如有需要请添加镜像源前缀）。') }}
                        </div>
                      </div>
                    </div>
                  </div>

                  <div class="w-full sm:w-[32rem] min-h-[70px] mt-2">
                    <div v-if="javaType === 'online'">
                      <t-select
                        v-model="selectedJavaVersion"
                        :options="javaVersionsWithOptions"
                        :placeholder="$t('请选择 Java 版本')"
                        class="!w-full sm:!w-64"
                      />
                    </div>
                    <div v-if="javaType === 'local'" class="flex items-center gap-3">
                      <t-select
                        v-model="customJavaPath"
                        :options="localJavaVersionsWithOptions"
                        :placeholder="$t('请选择 Java')"
                        class="!flex-1"
                      />
                      <t-button variant="base" theme="default" @click="fetchJavaVersions(true)">{{ $t('刷新') }}</t-button>
                    </div>
                    <div v-if="javaType === 'env'">
                      <t-input
                        model-value="java"
                        readonly
                        disabled
                        class="!font-mono !bg-zinc-100 dark:!bg-zinc-800/50"
                      />
                    </div>
                    <div v-if="javaType === 'custom'">
                      <t-input v-model="customJavaPath" placeholder="C:\Path\To\java.exe" class="!font-mono" />
                    </div>
                  </div>
                </div>
              </t-form-item>
              </div>
            </div>

            <div v-show="currentStep === 4" class="list-item-anim flex-1 pt-1">
              <div v-if="!useScriptMode" class="grid grid-cols-1 sm:grid-cols-2 gap-x-6 gap-y-6 w-full sm:w-[40rem]">
                <t-form-item :label="$t('最小内存')" name="minM" class="!mb-0">
                  <div class="flex items-center gap-2 w-full">
                    <div class="flex-1">
                      <t-input-number
                        v-model="minMComputed"
                        :min="0"
                        :decimal-places="minUnit === 'GB' ? 1 : 0"
                        placeholder="Xms"
                        theme="column"
                        class="!w-full"
                      />
                    </div>
                    <t-select v-model="minUnit" :options="unitOptions" :clearable="false" class="!w-20 shrink-0" />
                  </div>
                </t-form-item>

                <t-form-item :label="$t('最大内存')" name="maxM" class="!mb-0">
                  <div class="flex items-center gap-2 w-full">
                    <div class="flex-1">
                      <t-input-number
                        v-model="maxMComputed"
                        :min="0"
                        :decimal-places="maxUnit === 'GB' ? 1 : 0"
                        placeholder="Xmx"
                        theme="column"
                        class="!w-full"
                      />
                    </div>
                    <t-select v-model="maxUnit" :options="unitOptions" :clearable="false" class="!w-20 shrink-0" />
                  </div>
                </t-form-item>
              </div>

              <div
                v-if="isDockerMode"
                class="col-span-1 sm:col-span-2 mt-4 pt-4 border-t border-dashed border-zinc-200 dark:border-zinc-800 w-full sm:w-[40rem] list-item-anim"
              >
                <div class="mb-4">
                  <span class="text-sm font-bold text-[var(--td-text-color-primary)] block mb-2">{{ $t('Docker 网络模式') }}</span>
                  <t-radio-group v-model="networkMode" variant="default-filled" class="w-full">
                    <t-radio-button value="mapped">{{ $t('端口映射') }}</t-radio-button>
                    <t-radio-button value="host">{{ $t('Host 网络模式 (共用宿主机网络)') }}</t-radio-button>
                  </t-radio-group>
                </div>

                <template v-if="networkMode === 'mapped'">
                  <div class="flex items-center justify-between mb-3 mt-4">
                    <div class="flex flex-col">
                      <span class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('容器网络映射端口') }}</span>
                      <span class="text-[11px] text-zinc-400 mt-0.5">{{ $t('绑定宿主机端口与协议，供玩家外部连接') }}</span>
                    </div>
                    <t-button variant="outline" theme="primary" size="small" @click="addPortMapping">
                      <template #icon><t-icon name="add" /></template>{{ $t('增加端口映射') }}
                    </t-button>
                  </div>

                  <div
                    v-if="localPortList.length === 0"
                    class="p-4 rounded-xl border border-dashed border-zinc-200 dark:border-zinc-700 text-center text-xs text-zinc-400"
                  >
                    {{ $t('未公开任何网络端口，请点击右上角增加端口映射') }}
                  </div>

                  <div class="flex flex-col gap-3">
                    <div
                      v-for="(port, index) in localPortList"
                      :key="index"
                      class="flex items-center gap-3 list-item-anim"
                    >
                      <div class="flex-1 flex items-center gap-2 overflow-visible p-[2px] -m-[2px]">
                        <!-- 宿主机端口 -->
                        <t-input-number
                          v-model="port.host"
                          :min="1"
                          :max="65535"
                          :placeholder="$t('宿主机')"
                          theme="column"
                          class="flex-1 min-w-0"
                        />
                        <span class="text-zinc-400 shrink-0 font-bold">:</span>
                        <!-- 容器内部端口 -->
                        <t-input-number
                          v-model="port.container"
                          :min="1"
                          :max="65535"
                          :placeholder="$t('容器内')"
                          theme="column"
                          class="flex-1 min-w-0"
                        />

                        <!-- 协议选择下拉框 -->
                        <t-select v-model="port.protocol" size="medium" class="!w-[80px] shrink-0" :clearable="false">
                          <t-option label="TCP" value="tcp" />
                          <t-option label="UDP" value="udp" />
                        </t-select>
                      </div>

                      <!-- 删除按钮 -->
                      <t-button
                        shape="circle"
                        variant="text"
                        theme="danger"
                        size="small"
                        class="shrink-0 hover:!bg-red-500/10"
                        @click="removePortMapping(index)"
                      >
                        <t-icon name="delete" />
                      </t-button>
                    </div>
                  </div>
                </template>

                <div
                  v-else
                  class="p-4 rounded-xl border border-dashed border-zinc-200 dark:border-zinc-700 text-center text-xs text-zinc-400 mt-4"
                >
                  {{ $t('当前处于 Host 网络模式下，容器将共享宿主机的端口，无需额外配置端口映射') }}
                </div>

                <!-- 隐藏的表单验证字段绑定 -->
                <t-form-item name="DockerPorts" class="!mb-0 !mt-2" v-show="false">
                  <t-input v-model="formData.dockerPorts" />
                </t-form-item>
              </div>

              <t-form-item :label="useScriptMode ? $t('启动指令') : $t('JVM 参数')" name="args" :class="useScriptMode ? 'w-full sm:w-[40rem]' : '!mt-8 w-full sm:w-[40rem]'">
                <t-textarea
                  v-model="formData.args"
                  :placeholder="useScriptMode ? $t('例如: ./start.sh') : '-XX:+UseG1GC'"
                  :autosize="{ minRows: 3, maxRows: 6 }"
                  class="!font-mono !bg-transparent"
                />
              </t-form-item>
            </div>

            <div v-show="currentStep === 5" class="list-item-anim flex-1 pt-1">
              <div class="flex flex-col min-w-0 mb-8 pb-6 border-b border-zinc-200 dark:border-zinc-800">
                <div class="text-3xl font-extrabold text-[var(--td-text-color-primary)] truncate tracking-tight">
                  {{ formData.name }}
                </div>
                <div class="text-sm text-[var(--td-text-color-secondary)] mt-2 flex items-center gap-1.5 truncate">
                  <t-icon name="folder-open" class="opacity-70" />
                  {{ formData.path || $t('默认数据路径 (/DaemonData/Servers)') }}
                </div>
              </div>

              <div class="flex flex-col w-full">
                <div
                  class="flex flex-col sm:flex-row sm:items-center justify-between py-4 border-b border-dashed border-zinc-200 dark:border-zinc-800/80"
                >
                  <span class="text-sm text-[var(--td-text-color-secondary)] font-bold mb-1.5 sm:mb-0 shrink-0"
                    >{{ $t('服务端整合包') }}</span
                  >
                  <div class="flex flex-col sm:items-end text-left sm:text-right">
                    <div class="flex items-center gap-2">
                      <span
                        class="text-sm font-bold text-[var(--td-text-color-primary)] truncate max-w-[200px] sm:max-w-[300px]"
                        :title="packageSourceType === 'upload' ? uploadedFileName : formData.packageLocalPath"
                      >
                        {{ packageSourceType === 'upload' ? uploadedFileName : formData.packageLocalPath }}
                      </span>
                      <t-tag theme="primary" variant="light" size="small" class="!rounded">
                        {{ packageSourceType === 'upload' ? (packageFormat === 'mrpack' ? 'MRPACK' : 'ZIP') : $t('本机路径') }}
                      </t-tag>
                    </div>
                    <div v-if="packageSourceType === 'upload'" class="text-[11px] text-zinc-500 mt-1">
                      {{ $t('大小: {0}', [uploadedFileSize || $t('未知')]) }}
                    </div>
                  </div>
                </div>

                <div
                  class="flex flex-col sm:flex-row sm:items-center justify-between py-4 border-b border-dashed border-zinc-200 dark:border-zinc-800/80"
                >
                  <span class="text-sm text-[var(--td-text-color-secondary)] font-bold mb-1.5 sm:mb-0 shrink-0"
                    >{{ useScriptMode ? $t('启动脚本') : $t('启动核心 (Jar)') }}</span
                  >
                  <div class="flex flex-col sm:items-end text-left sm:text-right">
                    <div class="flex items-center gap-2">
                      <template v-if="useScriptMode">
                        <span
                          class="text-sm font-bold text-[var(--td-text-color-primary)] font-mono truncate max-w-[200px] sm:max-w-[300px]"
                          :title="selectedScript"
                          >{{ selectedScript }}</span
                        >
                        <t-tag theme="warning" variant="light" size="small" class="!rounded">{{ $t('自定义脚本') }}</t-tag>
                      </template>
                      <template v-else>
                        <span
                          class="text-sm font-bold text-[var(--td-text-color-primary)] truncate max-w-[200px] sm:max-w-[300px]"
                          :title="formData.core"
                          >{{ formData.core }}</span
                        >
                        <t-tag
                          v-if="detectedJars.length > 0"
                          theme="success"
                          variant="light"
                          size="small"
                          class="!rounded"
                          >{{ $t('整合包内核心') }}</t-tag
                        >
                        <t-tag
                          v-else-if="downloadType === 'online'"
                          theme="primary"
                          variant="light"
                          size="small"
                          class="!rounded"
                          >{{ $t('在线下载') }}</t-tag
                        >
                        <t-tag
                          v-else-if="downloadType === 'manual'"
                          theme="success"
                          variant="light"
                          size="small"
                          class="!rounded"
                          >{{ $t('自行上传') }}</t-tag
                        >
                        <t-tag v-else theme="warning" variant="light" size="small" class="!rounded">{{ $t('手动配置') }}</t-tag>
                      </template>
                    </div>
                    <div class="text-[11px] text-zinc-500 mt-1 truncate">
                      <span v-if="useScriptMode">{{ $t('使用整合包内置脚本启动') }}</span>
                      <span v-else-if="detectedJars.length > 0">{{ $t('已从压缩包中选定启动文件') }}</span>
                      <span v-else-if="downloadType === 'online'"
                        >{{ $t('来源: MSL 镜像源 ({0})', [formData.coreUrl ? $t('已匹配') : $t('未匹配')]) }}</span
                      >
                      <span v-else-if="downloadType === 'manual'">
                        {{ $t('来源: 本地上传 ({0})', [uploadedCoreFileSize || $t('已就绪')]) }}
                      </span>
                    </div>
                  </div>
                </div>

                <div
                  class="flex flex-col sm:flex-row sm:items-center justify-between py-4 border-b border-dashed border-zinc-200 dark:border-zinc-800/80"
                >
                  <span class="text-sm text-[var(--td-text-color-secondary)] font-bold mb-1.5 sm:mb-0 shrink-0"
                    >{{ $t('运行时生态') }}</span
                  >
                  <div class="flex flex-col sm:items-end text-left sm:text-right">
                    <div class="flex items-center gap-2">
                      <template v-if="useScriptMode">
                        <span class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('系统环境 (免 Java)') }}</span>
                        <t-tag theme="default" variant="light" size="small" class="!rounded">{{ $t('自定义模式') }}</t-tag>
                      </template>
                      <template v-else>
                        <span v-if="javaType === 'online'" class="text-sm font-bold text-[var(--td-text-color-primary)]"
                          >Java {{ selectedJavaVersion }}</span
                        >
                        <span
                          v-else-if="javaType === 'docker' && dockerImageType === 'preset'"
                          class="text-sm font-bold text-[var(--td-text-color-primary)]"
                          >{{ $t('MSLX 容器运行时') }}</span
                        >
                        <span
                          v-else-if="javaType === 'docker' && dockerImageType === 'custom'"
                          class="text-sm font-bold text-[var(--td-text-color-primary)]"
                          >{{ $t('自建隔离镜像生态') }}</span
                        >
                        <span
                          v-else
                          class="text-sm font-bold text-[var(--td-text-color-primary)] truncate max-w-[200px] sm:max-w-[300px]"
                          :title="formData.java"
                          >{{ formData.java }}</span
                        >

                        <t-tag v-if="javaType === 'online'" theme="success" variant="light" size="small" class="!rounded"
                          >{{ $t('自动安装') }}</t-tag
                        >
                        <t-tag
                          v-else-if="javaType === 'docker'"
                          theme="warning"
                          variant="light"
                          size="small"
                          class="!rounded"
                          >{{ $t('沙盒隔离') }}</t-tag
                        >
                        <t-tag
                          v-else-if="javaType === 'local'"
                          theme="primary"
                          variant="light"
                          size="small"
                          class="!rounded"
                          >{{ $t('本机环境') }}</t-tag
                        >
                        <t-tag v-else theme="default" variant="light" size="small" class="!rounded">{{ $t('自定义') }}</t-tag>
                      </template>
                    </div>
                    <div class="text-[11px] text-zinc-500 mt-1 truncate max-w-[250px] sm:max-w-[350px]">
                      <span v-if="useScriptMode">{{ $t('由启动脚本直接运行，跳过 Java 环境管理') }}</span>
                      <span v-else-if="javaType === 'online'">{{ $t('将自动从镜像源下载并解压 JDK') }}</span>
                      <span v-else-if="javaType === 'docker'"
                        >{{ $t('目标环境: {0} | 端口透传: {1}', [formData.dockerImage, formData.dockerPorts === '0' ? $t('Host网络') : formData.dockerPorts]) }}</span
                      >
                      <span v-else>{{ $t('目标环境: {0}', [formData.java]) }}</span>
                    </div>
                  </div>
                </div>

                <div
                  v-if="!useScriptMode"
                  class="flex flex-col sm:flex-row sm:items-center justify-between py-4 border-b border-dashed border-zinc-200 dark:border-zinc-800/80"
                >
                  <span class="text-sm text-[var(--td-text-color-secondary)] font-bold mb-1.5 sm:mb-0 shrink-0"
                    >{{ $t('内存分配 (JVM)') }}</span
                  >
                  <div class="flex items-center gap-3">
                    <span class="text-sm font-bold text-[var(--color-primary)]"
                      >{{ $t('初始 (Xms): {0} {1}', [minMComputed, minUnit]) }}</span
                    >
                    <t-icon name="arrow-right" class="text-zinc-300 dark:text-zinc-600" />
                    <span class="text-sm font-bold text-red-500 dark:text-red-400"
                      >{{ $t('最大 (Xmx): {0} {1}', [maxMComputed, maxUnit]) }}</span
                    >
                  </div>
                </div>

                <div
                  v-if="javaType === 'docker'"
                  class="flex flex-col sm:flex-row sm:items-start justify-between py-4 border-b border-dashed border-zinc-200 dark:border-zinc-800/80"
                >
                  <span class="text-sm text-[var(--td-text-color-secondary)] font-bold mb-1.5 sm:mb-0 shrink-0 mt-0.5"
                    >{{ $t('Docker 运行环境') }}</span
                  >
                  <div class="flex flex-col sm:items-end text-left sm:text-right w-full sm:max-w-md">
                    <div class="flex flex-wrap items-center sm:justify-end gap-2">
                      <span
                        class="text-xs font-mono font-bold bg-zinc-100 dark:bg-zinc-800 px-2 py-0.5 rounded text-zinc-700 dark:text-zinc-300 break-all"
                      >
                        {{ formData.dockerImage }}
                      </span>
                      <t-tag theme="warning" variant="light" size="small" class="!rounded">{{ $t('沙盒隔离') }}</t-tag>
                    </div>
                    <div class="text-[11px] text-zinc-500 mt-2 font-mono">
                      {{ $t('端口放行透传:') }}
                      <span class="text-[var(--color-primary)] font-bold">{{
                        formData.dockerPorts === '0' ? $t('Host网络透传') : formData.dockerPorts
                      }}</span>
                    </div>
                  </div>
                </div>

                <div v-if="formData.args" class="flex flex-col sm:flex-row sm:items-start justify-between py-4">
                  <span class="text-sm text-[var(--td-text-color-secondary)] font-bold mb-2 sm:mb-0 shrink-0 mt-1"
                    >{{ useScriptMode ? $t('启动指令') : $t('启动参数') }}</span
                  >
                  <div
                    class="text-xs font-mono text-[var(--td-text-color-secondary)] break-all leading-relaxed bg-zinc-50/50 dark:bg-zinc-800/30 p-2.5 rounded-lg border border-zinc-100 dark:border-zinc-800 text-left sm:text-right max-w-full sm:max-w-md"
                  >
                    {{ formData.args }}
                  </div>
                </div>
              </div>

              <t-alert
                theme="info"
                class="!mt-8 !rounded-xl !bg-[var(--color-primary)]/5 !border-[var(--color-primary)]/20"
              >
                <template #message
                  >{{ $t('确认无误后点击下方') }}
                  <strong class="text-[var(--color-primary)] mx-1">{{ $t('提交创建') }}</strong>{{ $t('，系统自动部署服务端。') }}</template
                >
              </t-alert>
            </div>

            <div class="mt-auto pt-6 border-t border-zinc-200 dark:border-zinc-700 flex items-center justify-between">
              <t-button v-if="currentStep > 0 && currentStep < 6" theme="default" @click="prevStep">{{ $t('上一步') }}</t-button>
              <div v-else></div>
              <div v-if="currentStep < 5" class="flex items-center gap-3">
                <t-button
                  v-if="currentStep === 1 && isUploading"
                  type="button"
                  theme="danger"
                  variant="outline"
                  @click="cancelCurrentUpload"
                  >{{ $t('取消上传') }}</t-button
                >
                <t-button
                  type="button"
                  theme="primary"
                  :loading="isUploading || isCheckingPackage"
                  @click="nextStep"
                  >{{ $t('下一步') }}</t-button
                >
              </div>
              <t-button v-if="currentStep === 5" theme="primary" type="submit" :loading="isSubmitting"
                >{{ $t('提交创建') }}</t-button
              >
            </div>
          </t-form>
        </div>

        <div v-if="isCreating || isFailed" class="h-full flex flex-col items-center justify-center py-8 list-item-anim">
          <div class="text-lg font-bold text-[var(--td-text-color-primary)] mb-2 tracking-tight">
            {{ isFailed ? $t('整合包实例部署已中止 / 失败 ({0})', [createdServerId]) : $t('正在创建整合包实例 ({0})', [createdServerId]) }}
          </div>
          <p class="text-sm text-[var(--td-text-color-secondary)] mb-6">
            {{ isFailed ? $t('任务已结束，您可以查看下方日志详情或点击按钮重新配置') : $t('正在解压文件并配置环境，请耐心等待...') }}
          </p>

          <div class="w-full max-w-lg !my-6">
            <t-progress
              theme="plump"
              :status="isFailed ? 'error' : 'active'"
              :percentage="progress"
              :label="`${progress.toFixed(0)}%`"
            />
          </div>

          <div
            class="w-full max-w-2xl bg-white/40 dark:bg-zinc-900/40 rounded-2xl border border-white/60 dark:border-zinc-700/50 p-4 h-64 flex flex-col mt-6 shadow-[0_4px_12px_rgba(0,0,0,0.02)]"
          >
            <div ref="logContainerRef" class="flex-1 overflow-y-auto custom-scrollbar pr-2">
              <div v-for="(log, index) in statusMessages" :key="index" class="text-xs font-mono mb-2 leading-relaxed">
                <span class="text-[var(--td-text-color-secondary)] mr-2">[{{ log.time }}]</span>
                <span :class="log.progress === -1 ? 'text-red-500 font-semibold' : 'text-[var(--td-text-color-primary)] font-medium'">{{ log.message }}</span>
              </div>
            </div>
          </div>
          <div class="mt-6 flex justify-center w-full gap-3">
            <t-button theme="danger" variant="outline" v-if="isCreating" @click="handleCancelCreation" :loading="isCanceling"
              >{{ $t('取消部署') }}</t-button
            >
            <template v-if="isFailed">
              <t-button theme="primary" @click="goToHome">{{ $t('重试 / 重新配置') }}</t-button>
              <t-button theme="default" @click="changeUrl('/instance/list')">{{ $t('返回服务端列表') }}</t-button>
            </template>
          </div>
        </div>

        <div
          v-if="isSuccess"
          class="h-full flex flex-col items-center justify-center py-8 list-item-anim min-h-[50vh] sm:min-h-[40vh]"
        >
          <t-icon name="check-circle" size="64px" class="text-[var(--color-success)]" />

          <div class="text-xl text-[var(--td-text-color-primary)] text-center font-medium leading-[22px] !mt-4">
            {{ $t('整合包服务器已部署成功') }}
          </div>

          <div class="text-sm text-[var(--td-text-color-secondary)] leading-[22px] !my-2 !mb-8">
            {{ $t('文件已解压，环境已配置就绪') }}
          </div>

          <div class="flex gap-4">
            <t-button
              @click="
                () => {
                  goToHome();
                  changeUrl('/instance/list');
                }
              "
              >{{ $t('返回服务端列表') }}</t-button
            >
            <t-button
              theme="default"
              @click="
                () => {
                  goToHome();
                  changeUrl(`/instance/console/${createdServerId}`);
                }
              "
              >{{ $t('前往控制台') }}</t-button
            >
          </div>
        </div>
      </div>
    </div>

    <t-dialog
      v-model:visible="showMetadataDialog"
      :header="$t('检测到实例配置元数据')"
      width="400px"
      @confirm="applyMetadata"
      @cancel="showMetadataDialog = false"
    >
      <p class="text-sm text-[var(--td-text-color-secondary)]">{{ $t('该整合包包含原本的服务端配置参数 (例如内存、Java版本和启动参数)。是否要自动应用这些配置？') }}</p>
    </t-dialog>

    <host-file-selector v-model:visible="showHostFileSelector" search-pattern="*.zip;*.mrpack" @select="onHostFileSelected" />
    <server-core-selector v-model:visible="showCoreSelector" @confirm="onCoreSelected" />
  </div>
</template>

<style scoped lang="less">
@import '@/style/scrollbar';
@reference "@/style/tailwind/index.css";

/* 进场动画 */
.list-item-anim {
  animation: slideUp 0.4s cubic-bezier(0.2, 0.8, 0.2, 1) backwards;
}
@keyframes slideUp {
  from {
    opacity: 0;
    transform: translateY(16px);
  }
  to {
    opacity: 1;
    transform: translateY(0);
  }
}

.custom-scrollbar {
  .scrollbar-mixin();
}

:deep(.custom-steps) {
  .t-steps-item__inner {
    @apply !flex !items-start !gap-4 !pb-8 !m-0;
  }

  .t-steps-item__icon {
    @apply !w-8 !h-8 !rounded-full !flex !items-center !justify-center !border-2 !text-sm !font-extrabold !bg-transparent !transition-colors !duration-300 !z-10 !relative;
  }
  .t-steps-item--process .t-steps-item__icon {
    @apply !border-[var(--color-primary)] !text-[var(--color-primary)] !bg-[var(--color-primary)]/10 shadow-[0_0_12px_var(--color-primary-light)]/40;
  }
  .t-steps-item--default .t-steps-item__icon {
    @apply !border-zinc-200 dark:!border-zinc-700 !text-zinc-400 dark:!text-zinc-500 !bg-transparent;
  }
  .t-steps-item--finish .t-steps-item__icon {
    @apply !border-[var(--color-success)] !text-[var(--color-success)] !bg-[var(--color-success)]/10;
  }

  .t-steps-item__title {
    @apply !text-sm !font-extrabold !text-zinc-800 dark:!text-zinc-200 !leading-none !mb-1.5 !transition-colors;
  }
  .t-steps-item--process .t-steps-item__title {
    @apply !text-[var(--color-primary)];
  }
  .t-steps-item__description {
    @apply !text-xs !font-medium !text-zinc-500 dark:!text-zinc-400 !leading-relaxed;
  }

  .t-steps-item:not(:last-child)::after {
    content: '';
    @apply !absolute !w-[2px] !bg-zinc-200 dark:!bg-zinc-700 !top-8 !bottom-0 !left-[15px] !z-0;
  }
  .t-steps-item--finish:not(:last-child)::after {
    @apply !bg-[var(--color-primary)]/50;
  }
}
</style>
