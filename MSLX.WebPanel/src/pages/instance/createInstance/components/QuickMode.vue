<script setup lang="ts">
import { locale, t } from '@/i18n';
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue';
import { type FormRules, MessagePlugin } from 'tdesign-vue-next';
import { HubConnection, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { useUserStore } from '@/store';
import { getHubUrl, getHubOptions } from '@/utils/hub';

import ServerCoreSelector from './ServerCoreSelector.vue';
import { getJavaVersionList } from '@/api/mslapi/java';
import { getLocalJavaList } from '@/api/localJava';
import { postCreateInstanceQuickMode, cancelCreationWithConfirm } from '@/api/instance';
import { deleteUpload } from '@/api/files';
import { CreateInstanceQucikModeModel } from '@/api/model/instance';
import { changeUrl } from '@/router';
import { useInstanceListStore } from '@/store/modules/instance';
import { UploadCanceledError, useFileUpload } from '@/hooks/useFileUpload';
import { parseMcVersion, getRecommendedJava } from './javaRecommendation';
import DockerImageSelector from '@/components/docker-image-selector/index.vue';
import {
  readCreateInstanceDraft,
  removeCreateInstanceDraft,
  saveCreateInstanceDraft,
} from '../createInstanceDraft';

const {
  isUploading,
  uploadProgress,
  uploadedFileName,
  uploadedFileSize,
  startUpload,
  cancelUpload,
  removeUploadData,
  restorePendingUpload,
} =
  useFileUpload();

const cancelCurrentUpload = async () => {
  await cancelUpload();
  MessagePlugin.info(t('已取消当前上传，可以重新选择文件'));
};

// 状态管理
const userStore = useUserStore();
const formRef = ref(null);

const instanceListstore = useInstanceListStore();

const currentStep = ref(0);
const isSubmitting = ref(false);

const isCreating = ref(false);
const isSuccess = ref(false);
const isFailed = ref(false);
const progress = ref(0);
const statusMessages = ref<{ time: string; message: string; progress: number | null }[]>([]);
const hubConnection = ref<HubConnection | null>(null);
const createdServerId = ref<string | null>(null);
const logContainerRef = ref<HTMLDivElement | null>(null); // 日志容器dom

// 核心选择相关状态
const downloadType = ref('online'); // 'online' | 'manual'
const showCoreSelector = ref(false);

// Input DOM 引用
const uploadInputRef = ref<HTMLInputElement | null>(null);

// Java 选择相关状态
const javaType = ref('online');
const javaVersions = ref<{ label: string; value: string }[]>([]);
const localJavaVersions = ref<{ label: string; value: string }[]>([]);
const localJavaVersionsRaw = ref<any[]>([]);
const selectedJavaVersion = ref('');
const customJavaPath = ref('');
const onlineGameVersion = ref('');

const detectedGameVersion = computed(() => {
  if (downloadType.value === 'online') {
    return onlineGameVersion.value;
  }
  return parseMcVersion(formData.value.core);
});

const recommendedJavaVersion = computed(() => {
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

const fetchJavaVersions = async (force: boolean = false) => {
  try {
    if (force) {
      MessagePlugin.info(t('正在刷新Java版本列表(重新扫描耗时较长)...'));
    }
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
    if (force) {
      MessagePlugin.success(t('已刷新Java版本列表'));
    }
  } catch (e: any) {
    MessagePlugin.warning(t('获取在线Java版本失败: {0}', [e.message]));
  }
};

onMounted(async () => {
  restoreQuickDraft();
  restoringDraft.value = false;
  fetchJavaVersions();
  const pending = await restorePendingUpload('core');
  if (pending) {
    currentStep.value = 1;
    if (pending.file) {
      try {
        formData.value.core = pending.record.fileName;
        formData.value.coreUrl = '';
        formData.value.coreFileKey = await startUpload(pending.file, {
          resumeRecord: pending.record,
          fileHandle: pending.fileHandle,
          kind: 'core',
        });
      } catch {
        // 保留草稿，用户可以重新选择文件。
      }
    }
  }
});

const formData = ref(<CreateInstanceQucikModeModel>{
  name: t('新建服务器'),
  path: '',
  java: '',
  core: '',
  coreUrl: '',
  coreSha256: '',
  coreFileKey: '', // 上传成功后的 Key
  packageFileKey: '',
  minM: 1024,
  maxM: 4096,
  args: '',
  dockerImage: 'MSLX://DockerImage/Java/25',
  dockerPorts: '25565:25565',
});

// 处理内存的单位
const unitOptions = [
  { label: 'GB', value: 'GB' },
  { label: 'MB', value: 'MB' },
];

const minUnit = ref('GB');
const maxUnit = ref('GB');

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

// docker相关
const dockerImageType = ref('preset'); // 'preset' | 'custom'
const dockerImagePresetVersion = ref('25'); // 默认 Java 25

// 监听预设版本的变动
watch([javaType, dockerImageType, dockerImagePresetVersion], ([jType, type, ver]) => {
  if (jType === 'docker') {
    if (type === 'preset') {
      formData.value.dockerImage = `MSLX://DockerImage/Java/${ver}`;
    }
  }
});

const localPortList = ref<{ host: number; container: number; protocol: 'tcp' | 'udp' }[]>([
  { host: 25565, container: 25565, protocol: 'tcp' },
]);

const networkMode = ref<'mapped' | 'host'>('mapped');
const restoringDraft = ref(true);

function restoreQuickDraft() {
  const draft = readCreateInstanceDraft<{
    currentStep: number;
    formData: CreateInstanceQucikModeModel;
    downloadType: string;
    javaType: string;
    selectedJavaVersion: string;
    customJavaPath: string;
    onlineGameVersion: string;
    minUnit: string;
    maxUnit: string;
    dockerImageType: string;
    dockerImagePresetVersion: string;
    localPortList: typeof localPortList.value;
    networkMode: typeof networkMode.value;
  }>('quick');
  const state = draft?.state;
  if (!state) return;
  if (state.formData) formData.value = { ...formData.value, ...state.formData };
  if (typeof state.currentStep === 'number') currentStep.value = Math.max(0, Math.min(4, state.currentStep));
  if (state.downloadType) downloadType.value = state.downloadType;
  if (state.javaType) javaType.value = state.javaType;
  if (state.selectedJavaVersion) selectedJavaVersion.value = state.selectedJavaVersion;
  if (state.customJavaPath) customJavaPath.value = state.customJavaPath;
  if (state.onlineGameVersion) onlineGameVersion.value = state.onlineGameVersion;
  if (state.minUnit) minUnit.value = state.minUnit;
  if (state.maxUnit) maxUnit.value = state.maxUnit;
  if (state.dockerImageType) dockerImageType.value = state.dockerImageType;
  if (state.dockerImagePresetVersion) dockerImagePresetVersion.value = state.dockerImagePresetVersion;
  if (state.localPortList) localPortList.value = state.localPortList;
  if (state.networkMode) networkMode.value = state.networkMode;
}

function persistQuickDraft() {
  if (restoringDraft.value) return;
  saveCreateInstanceDraft('quick', {
    currentStep: currentStep.value,
    formData: { ...formData.value },
    downloadType: downloadType.value,
    javaType: javaType.value,
    selectedJavaVersion: selectedJavaVersion.value,
    customJavaPath: customJavaPath.value,
    onlineGameVersion: onlineGameVersion.value,
    minUnit: minUnit.value,
    maxUnit: maxUnit.value,
    dockerImageType: dockerImageType.value,
    dockerImagePresetVersion: dockerImagePresetVersion.value,
    localPortList: localPortList.value,
    networkMode: networkMode.value,
  });
}

watch(
  [formData, currentStep, downloadType, javaType, selectedJavaVersion, customJavaPath, onlineGameVersion, minUnit, maxUnit, dockerImageType, dockerImagePresetVersion, localPortList, networkMode],
  persistQuickDraft,
  { deep: true },
);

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

  // 在线Java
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

  // 本地Java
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

// 监听选择java的状态变量 修改表单数据
watch(
  [javaType, selectedJavaVersion, customJavaPath, () => formData.value.dockerImage],
  ([type, ver, path, dockerImg]) => {
    if (type === 'env') {
      formData.value.java = 'java';
    } else if (type === 'custom') {
      formData.value.java = path;
    } else if (type === 'local') {
      formData.value.java = path;
    } else if (type === 'online') {
      formData.value.java = ver ? `MSLX://Java/${ver}` : '';
    } else if (type === 'docker') {
      formData.value.java = dockerImg.startsWith('MSLX://') ? 'docker-java' : 'docker-custom';
    }

    if (formData.value.java) {
      formRef.value?.validate({ fields: ['java'] });
    }
  },
  { immediate: true },
);

// 表单校验规则
const FORM_RULES = computed<FormRules>(() => {
  return {
    name: [{ required: true, message: t('实例名称不能为空'), trigger: 'blur' }],
    java: [{ required: true, message: t('请配置 Java 环境'), trigger: 'change' }],
    core: [{ required: true, message: t('核心名称/文件不能为空'), trigger: 'change' }],
    coreUrl: [
      {
        validator: (val) => {
          if (downloadType.value === 'online') {
            if (!val) return { result: false, message: t('请选择一个服务端核心'), type: 'error' };
            if (val && !/^https?:\/\/.+/.test(val))
              return { result: false, message: t('下载地址必须以 http(s) 开头'), type: 'error' };
          }
          return true;
        },
        trigger: 'change',
      },
    ],
    coreFileKey: [
      {
        validator: (val) => {
          if (downloadType.value === 'manual' && !val) {
            return { result: false, message: t('请上传核心文件'), type: 'error' };
          }
          return true;
        },
        trigger: 'change',
      },
    ],
    minM: [{ required: true, min: 1, message: t('最小内存必须大于0'), trigger: 'blur' }],
    maxM: [{ required: true, min: 1, message: t('最大内存必须大于0'), trigger: 'blur' }],
    dockerPorts: [
      {
        validator: (val) => {
          if (javaType.value === 'docker' && val && val !== '0') {
            if (!/^(0|^([0-9]+:[0-9]+)(,[0-9]+:[0-9]+)*)$/.test(val)) {
              return { result: false, message: t('端口格式错误，例 \'25565:25565\' 或多个以逗号隔开'), type: 'error' };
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
  ['core', 'coreUrl', 'coreSha256', 'coreFileKey'],
  ['java'],
  ['minM', 'maxM', 'args'],
  [],
];

// 步骤导航
const prevStep = () => {
  if (currentStep.value > 0) {
    currentStep.value -= 1;
  }
};

const nextStep = async () => {
  if (currentStep.value === 1) {
    if (downloadType.value === 'online') {
      if (!formData.value.coreUrl || !formData.value.core) {
        MessagePlugin.warning(t('请点击按钮选择一个服务端核心'));
        return;
      }
    } else if (downloadType.value === 'custom') {
      if (!formData.value.core) {
        MessagePlugin.warning(t('请输入核心文件名'));
        return;
      }
    } else {
      if (!formData.value.coreFileKey) {
        MessagePlugin.warning(t('请先上传核心文件'));
        return;
      }
    }
  }

  const validateResult = await formRef.value.validate();
  if (validateResult === true) {
    if (currentStep.value < 4) currentStep.value += 1;
    return;
  }

  const fieldsToValidate = new Set(stepValidationFields[currentStep.value]);
  const hasErrorInCurrentStep = Object.keys(validateResult).some((field) => fieldsToValidate.has(field));

  if (hasErrorInCurrentStep) {
    MessagePlugin.warning(t('请检查当前步骤的输入'));
  } else {
    if (currentStep.value < 4) {
      currentStep.value += 1;
    }
  }
};

const onCoreSelected = (data: { core: string; version: string; url: string; sha256: string; filename: string }) => {
  formData.value.core = data.filename;
  formData.value.coreUrl = data.url;
  formData.value.coreSha256 = data.sha256;
  formData.value.coreFileKey = '';
  onlineGameVersion.value = data.version;
  MessagePlugin.success(t('已选择: {0} ({1})', [data.core, data.version]));

  formRef.value.validate({ fields: ['core', 'coreUrl'] });
};

// --- 上传文件 ---
const triggerFileSelect = () => {
  uploadInputRef.value?.click();
};

const onFileChange = async (event: Event) => {
  const input = event.target as HTMLInputElement;
  if (!input.files || input.files.length === 0) return;

  // 删除旧临时文件
  if (formData.value.coreFileKey) {
    try {
      await deleteUpload(formData.value.coreFileKey);
      console.log('旧临时文件已清理:', formData.value.coreFileKey);
    } catch (e) {
      console.warn('清理旧文件失败，可能文件已过期', e);
    }
  }

  const file = input.files[0];

  // 预重置表单相关状态
  formData.value.core = file.name;
  formData.value.coreUrl = '';
  formData.value.coreSha256 = '';
  formData.value.coreFileKey = '';

  try {
    const finalKey = await startUpload(file, { kind: 'core' });
    formData.value.coreFileKey = finalKey;
    MessagePlugin.success(t('核心文件上传成功！'));

    // 触发单独立法校验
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

const removeUploadedFile = async () => {
  if (formData.value.coreFileKey) {
    // 清理云端暂存文件
    await removeUploadData();
    formData.value.coreFileKey = '';
    formData.value.core = '';
    MessagePlugin.success(t('文件已移除'));
  }
};
// --- 上传相关 ---

// 提交 & SignalR 状态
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
  const isValid = validateResult === true;

  if (!isValid) {
    MessagePlugin.warning(t('请检查表单所有内容'));
    return;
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

  if (downloadType.value === 'manual') {
    apiData.coreUrl = null;
    apiData.coreSha256 = null;
  } else {
    apiData.coreFileKey = null;
  }

  try {
    const response = await postCreateInstanceQuickMode(apiData);
    const serverId = response.serverId;
    if (!serverId) {
      throw new Error(t('服务器未返回 ServerId'));
    }

    createdServerId.value = serverId.toString();
    isCreating.value = true;
    isFailed.value = false;
    currentStep.value = 5;

    await startSignalRConnection(createdServerId.value);
  } catch (error: any) {
    const errorMessage = error.message || t('创建请求失败，请检查网络或后端服务');
    MessagePlugin.error(errorMessage);
    isSubmitting.value = false;
  }
};

// SignalR 主要链接方法
const startSignalRConnection = async (serverId: string) => {
  let isSuccessHandled = false;
  const hubUrlStr = getHubUrl('/api/hubs/creationProgressHub');

  hubConnection.value = new HubConnectionBuilder()
    .withUrl(hubUrlStr, getHubOptions(hubUrlStr))
    .configureLogging(LogLevel.Information)
    .build();

  const addLog = (message: string, progress: number | null = null) => {
    statusMessages.value.push({
      time: new Date().toLocaleTimeString(locale),
      message,
      progress,
    });

    nextTick(() => {
      if (logContainerRef.value) {
        logContainerRef.value.scrollTop = logContainerRef.value.scrollHeight;
      }
    });
  };

  hubConnection.value.on('StatusUpdate', (id, message, prog) => {
    if (id.toString() !== serverId) return;

    addLog(message, prog);

    if (prog !== null && prog >= 0) {
      progress.value = prog;
    }

    if (prog === 100) {
      isSuccessHandled = true;
      MessagePlugin.success(t('服务器创建成功！'));
      hubConnection.value?.stop();
      isCreating.value = false;
      isSuccess.value = true;
      isFailed.value = false;
      currentStep.value = 6;
      isSubmitting.value = false;
      instanceListstore.refreshInstanceList();
    } else if (prog === -1) {
      MessagePlugin.error(message || t('创建过程中发生未知错误'));
      hubConnection.value?.stop();
      isCreating.value = false;
      isFailed.value = true;
      isSubmitting.value = false;
    }
  });

  try {
    await hubConnection.value.start();
    addLog(t('已连接到实时进度服务...'));

    await hubConnection.value.invoke('TrackServer', serverId);
    addLog(t('已订阅任务，等待服务器响应...'));
  } catch (err: any) {
    if (!isSuccessHandled) {
      addLog(t('SignalR 连接失败: {0}', [err.message]), -1);
      MessagePlugin.error(t('无法连接到实时进度服务'));
      isCreating.value = false;
      isFailed.value = true;
      isSubmitting.value = false;
    }
  }
};

onUnmounted(() => {
  hubConnection.value?.stop();
  // 移除了组件内生硬的局部上传中断控制，交给 Hook 内部自动进行生命周期熔断守护
});

const goToHome = () => {
  isSuccess.value = false;
  isFailed.value = false;
  isCreating.value = false;
  currentStep.value = 0;
  formData.value = {
    ...formData.value,
    name: t('新建服务器'),
    core: '',
    coreUrl: '',
    coreSha256: '',
    path: '',
    args: '',
    coreFileKey: '',
  };
  downloadType.value = 'online';
  javaType.value = 'online';
  customJavaPath.value = '';
  onlineGameVersion.value = '';

  // 视图重置时同步清理 hook 历史状态
  removeUploadData();
  removeCreateInstanceDraft('quick');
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
          <t-step-item :title="$t('基本信息')" :content="$t('填写实例名称和路径')" />
          <t-step-item :title="$t('核心文件')" :content="$t('指定核心文件及下载')" />
          <t-step-item :title="$t('Java 环境')" :content="$t('配置 Java 运行时')" />
          <t-step-item :title="$t('资源配置')" :content="$t('设置内存与 JVM 参数')" />
          <t-step-item :title="$t('确认信息')" :content="$t('核对并提交')" />
          <t-step-item :title="$t('创建实例')" :content="$t('提交并等待创建')" />
          <t-step-item :title="$t('完成')" :content="$t('查看创建结果')" />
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

            <!-- 核心文件 -->
            <div v-show="currentStep === 1" class="list-item-anim flex-1 pt-1">
              <t-form-item :label="$t('选择您的Minecraft开服使用的服务端核心')" class="!mb-5">
                <t-radio-group v-model="downloadType" variant="default-filled">
                  <t-radio-button value="online">{{ $t('在线下载 (推荐)') }}</t-radio-button>
                  <t-radio-button value="manual">{{ $t('选择本地文件') }}</t-radio-button>
                  <t-radio-button value="custom">{{ $t('自定义文件名') }}</t-radio-button>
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
                        {{ $t('点击打开服务端核心选择库') }}
                      </t-button>

                      <div
                        v-if="formData.core"
                        class="flex items-center gap-3 mt-4 p-3 bg-transparent rounded-lg border border-[var(--color-primary)]/40 relative overflow-hidden group"
                      >
                        <div class="absolute left-0 top-0 bottom-0 w-1 bg-[var(--color-primary)] opacity-80"></div>
                        <t-icon name="check-circle-filled" class="text-[var(--color-primary)] text-xl shrink-0 ml-1" />
                        <div class="flex-1 min-w-0">
                          <div class="font-bold text-sm text-[var(--td-text-color-primary)] truncate">
                            {{ formData.core }}
                          </div>
                          <div class="text-[11px] text-[var(--td-text-color-secondary)] truncate mt-0.5">
                            {{ $t('MSLX 将在稍后帮您自动下载此文件...') }}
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
                            onlineGameVersion = '';
                          "
                        >
                          <t-icon name="close" />
                        </t-button>
                      </div>
                    </div>
                  </t-form-item>
                  <input v-model="formData.coreSha256" type="hidden" />
                </div>

                <div v-if="downloadType === 'manual'">
                  <t-form-item :label="$t('上传核心文件')" name="coreFileKey" class="!mb-0">
                    <div class="w-full">
                      <input
                        ref="uploadInputRef"
                        accept=".jar"
                        type="file"
                        style="display: none"
                        @change="onFileChange"
                      />

                      <t-button
                        v-if="!isUploading && !formData.coreFileKey"
                        variant="outline"
                        class="!w-full !justify-start !pl-4 !h-10 !bg-transparent border-zinc-200 dark:border-zinc-700 hover:!border-[var(--color-primary)]"
                        @click="triggerFileSelect"
                      >
                        <template #icon><t-icon name="upload" class="opacity-70" /></template>
                        {{ $t('点击选择文件并上传 (.jar)') }}
                      </t-button>

                      <div
                        v-if="isUploading"
                        class="w-full bg-transparent p-4 mt-4 rounded-lg border border-[var(--color-primary)]/40"
                      >
                        <div class="text-sm font-bold text-[var(--td-text-color-primary)] mb-2 truncate">
                          {{ $t('正在上传: {0} ({1})', [uploadedFileName, uploadedFileSize]) }}
                        </div>
                        <t-progress
                          theme="line"
                          :percentage="uploadProgress"
                          :label="`${Math.round(uploadProgress)}%`"
                        />
                        <div class="text-[11px] text-zinc-500 mt-2 text-center">{{ $t('别着急，喝杯茶🍵...') }}</div>
                      </div>

                      <div
                        v-if="formData.coreFileKey && !isUploading"
                        class="flex items-center gap-3 mt-4 p-3 bg-transparent rounded-lg border border-[var(--color-success)]/40 relative overflow-hidden"
                      >
                        <div class="absolute left-0 top-0 bottom-0 w-1 bg-[var(--color-success)] opacity-80"></div>
                        <t-icon name="check-circle-filled" class="text-[var(--color-success)] text-xl shrink-0 ml-1" />
                        <div class="flex-1 min-w-0">
                          <div class="font-bold text-sm text-[var(--td-text-color-primary)] truncate">
                            {{ uploadedFileName }}
                          </div>
                          <div class="text-[11px] text-[var(--td-text-color-secondary)] truncate mt-0.5">
                            {{ $t('{0} | 已上传准备就绪', [uploadedFileSize]) }}
                          </div>
                        </div>
                        <div class="flex items-center gap-1 shrink-0">
                          <t-button shape="square" variant="text" theme="primary" @click="triggerFileSelect"
                            ><t-icon name="swap"
                          /></t-button>
                          <t-button shape="square" variant="text" theme="danger" @click="removeUploadedFile"
                            ><t-icon name="delete"
                          /></t-button>
                        </div>
                      </div>
                    </div>
                  </t-form-item>
                </div>

                <div v-if="downloadType === 'custom'">
                  <t-alert theme="warning" class="!mb-5 !rounded-xl">
                    <template #message
                      >{{ $t('此模式通常用于服务器目录中已经存在核心文件，或者您打算稍后手动通过文件管理上传核心。') }}</template
                    >
                  </t-alert>
                  <t-form-item :label="$t('核心文件名')" name="core" class="!mb-0">
                    <template #help
                      ><span class="text-[11px] text-zinc-500 mt-1 inline-block"
                        >{{ $t('请确保文件名包含后缀，例如: server.jar') }}</span
                      ></template
                    >
                    <t-input v-model="formData.core" :placeholder="$t('请输入核心文件名')" class="!font-mono" />
                  </t-form-item>
                </div>
              </div>
            </div>

            <!-- Java 环境 -->
            <div v-show="currentStep === 2" class="list-item-anim flex-1 pt-1">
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
                    <t-radio-button value="local">{{ $t('选择电脑上的 Java') }}</t-radio-button>
                    <t-radio-button value="env">{{ $t('环境变量') }}</t-radio-button>
                    <t-radio-button value="custom">{{ $t('自定义路径') }}</t-radio-button>
                    <t-radio-button value="docker">{{ $t('Docker 容器环境 🐳') }}</t-radio-button>
                  </t-radio-group>
                  <t-alert v-if="javaType === 'docker'" class="!mb-5" theme="info"
                    >{{ $t('使用容器环境前请确保您的宿主机已经安装了') }}
                    <b>Docker</b> {{ $t('，否则会导致无法启动。如果您不知道这是什么，请不要选择此项！') }}</t-alert
                  >

                  <div
                    v-if="javaType === 'docker'"
                    class="list-item-anim border border-zinc-200 dark:border-zinc-800 rounded-2xl p-4 bg-zinc-50/30 dark:bg-zinc-900/10 w-full sm:w-[32rem]"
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
                        :placeholder="$t('输入或选择本地镜像，例如: library/openjdk:17-slim')"
                      />
                      <div class="text-[11px] text-amber-500 mt-2">
                        {{ $t('⚠️ 提示：使用自定义公共镜像创建时，系统将通过终端执行标准 docker pull，请确保网络通畅（如有需要请添加镜像源前缀）。') }}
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
                      <div class="text-[11px] text-[var(--td-text-color-secondary)] mt-2 font-medium">
                        {{ $t('将下载并使用 Java {0}', [selectedJavaVersion || '?']) }}
                        <span class="font-mono bg-zinc-100 dark:bg-zinc-800 px-1 rounded ml-1"
                          >{{ userStore.userInfo.systemInfo.osType.toLowerCase().replace('os', '') }} /
                          {{ userStore.userInfo.systemInfo.osArchitecture.toLowerCase() }}</span
                        >
                      </div>
                    </div>

                    <div v-if="javaType === 'local'" class="flex items-center gap-3">
                      <t-select
                        v-model="customJavaPath"
                        :options="localJavaVersionsWithOptions"
                        :placeholder="$t('请选择 Java 版本')"
                        class="!flex-1"
                      />
                      <t-button variant="outline" theme="primary" @click="fetchJavaVersions(true)">{{ $t('重新扫描') }}</t-button>
                    </div>

                    <div v-if="javaType === 'env'">
                      <t-input
                        model-value="java"
                        readonly
                        disabled
                        class="!font-mono !bg-zinc-100 dark:!bg-zinc-800/50"
                      />
                      <div class="text-[11px] text-zinc-500 mt-2 font-medium">{{ $t('将使用系统环境变量中的 java 命令') }}</div>
                    </div>

                    <div v-if="javaType === 'custom'">
                      <t-input
                        v-model="customJavaPath"
                        :placeholder="$t('例如: C:\\Program Files\\Java\\jdk-17\\bin\\java.exe')"
                        class="!font-mono"
                      />
                    </div>
                  </div>
                </div>
              </t-form-item>
            </div>

            <div v-show="currentStep === 3" class="list-item-anim flex-1 pt-1">
              <div class="grid grid-cols-1 sm:grid-cols-2 gap-x-6 gap-y-6 w-full sm:w-[40rem]">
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
                v-if="javaType === 'docker'"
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
                      <template #icon><t-icon name="add" /></template>
                      {{ $t('增加端口映射') }}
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
                        <!-- 容器内端口 -->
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

                <!-- 隐藏的表单项 -->
                <t-form-item name="DockerPorts" v-show="false" class="!mb-0 !mt-2">
                  <t-input v-model="formData.dockerPorts" />
                </t-form-item>
              </div>

              <t-form-item :label="$t('额外 JVM 参数 (可选)')" name="args" class="!mt-8 w-full sm:w-[40rem]">
                <template #help
                  ><span class="text-[11px] text-zinc-500 mt-1 inline-block">{{ $t('例如: -XX:+UseG1GC') }}</span></template
                >
                <t-textarea
                  v-model="formData.args"
                  placeholder="-XX:+UseG1GC"
                  :autosize="{ minRows: 3, maxRows: 6 }"
                  class="!font-mono !bg-transparent"
                />
              </t-form-item>
            </div>

            <div v-show="currentStep === 4" class="list-item-anim flex-1 pt-1">
              <div class="flex flex-col min-w-0 mb-8 pb-6 border-b border-zinc-200 dark:border-zinc-800">
                <div class="text-xl font-extrabold text-[var(--td-text-color-primary)] truncate tracking-tight">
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
                    >{{ $t('服务端核心') }}</span
                  >
                  <div class="flex flex-col sm:items-end text-left sm:text-right">
                    <div class="flex items-center gap-2">
                      <span
                        class="text-sm font-bold text-[var(--td-text-color-primary)] truncate max-w-[200px] sm:max-w-[300px]"
                        >{{ formData.core || $t('未指定') }}</span
                      >
                      <t-tag
                        v-if="downloadType === 'online'"
                        theme="primary"
                        variant="light"
                        size="small"
                        class="!rounded"
                        >{{ $t('在线下载') }}</t-tag
                      >
                      <t-tag
                        v-else-if="downloadType === 'manual'"
                        theme="warning"
                        variant="light"
                        size="small"
                        class="!rounded"
                        >{{ $t('手动上传') }}</t-tag
                      >
                      <t-tag v-else theme="default" variant="light" size="small" class="!rounded">{{ $t('自定义') }}</t-tag>
                    </div>
                    <div class="text-[11px] text-zinc-500 mt-1">
                      <span v-if="downloadType === 'online'"
                        >{{ $t('来源: MSL 镜像源 ({0})', [formData.coreUrl ? $t('已匹配') : $t('未匹配')]) }}</span
                      >
                      <span v-else>{{ $t('大小: {0}', [uploadedFileSize || $t('未知')]) }}</span>
                    </div>
                  </div>
                </div>

                <div
                  class="flex flex-col sm:flex-row sm:items-center justify-between py-4 border-b border-dashed border-zinc-200 dark:border-zinc-800/80"
                >
                  <span class="text-sm text-[var(--td-text-color-secondary)] font-bold mb-1.5 sm:mb-0 shrink-0"
                    >{{ $t('Java 运行时') }}</span
                  >
                  <div class="flex flex-col sm:items-end text-left sm:text-right">
                    <div class="flex items-center gap-2">
                      <span v-if="javaType === 'online'" class="text-sm font-bold text-[var(--td-text-color-primary)]"
                        >Java {{ selectedJavaVersion }}</span
                      >
                      <span
                        v-else-if="javaType === 'docker'"
                        class="text-sm font-bold text-[var(--td-text-color-primary)]"
                        >{{ $t('MSLX Docker 运行环境') }}</span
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
                    </div>
                    <div class="text-[11px] text-zinc-500 mt-1 truncate max-w-[250px] sm:max-w-[350px]">
                      <span v-if="javaType === 'online'">{{ $t('将自动从镜像源下载并解压 JDK') }}</span>
                      <span v-else-if="javaType === 'docker'">{{ $t('目标环境: 沙盒隔离镜像 ({0})', [formData.dockerImage]) }}</span>
                      <span v-else>{{ $t('目标环境: {0}', [formData.java]) }}</span>
                    </div>
                  </div>
                </div>

                <div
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

                <div class="flex flex-col sm:flex-row sm:items-start justify-between py-4">
                  <span class="text-sm text-[var(--td-text-color-secondary)] font-bold mb-2 sm:mb-0 shrink-0 mt-1"
                    >{{ $t('启动参数') }}</span
                  >
                  <div
                    v-if="formData.args"
                    class="text-xs font-mono text-[var(--td-text-color-secondary)] break-all leading-relaxed bg-zinc-50/50 dark:bg-zinc-800/30 p-2.5 rounded-lg border border-zinc-100 dark:border-zinc-800 text-left sm:text-right max-w-full sm:max-w-md"
                  >
                    {{ formData.args }}
                  </div>
                  <div v-else class="text-sm text-zinc-500 mt-1">{{ $t('无额外参数') }}</div>
                </div>
              </div>

              <t-alert
                theme="info"
                class="!mt-8 !rounded-xl !bg-[var(--color-primary)]/5 !border-[var(--color-primary)]/20"
              >
                <template #message
                  >{{ $t('确认无误后点击下方') }}
                  <strong class="text-[var(--color-primary)] mx-1">{{ $t('提交创建') }}</strong
                  >{{ $t('，系统将自动开始下载资源并部署实例。') }}</template
                >
              </t-alert>
            </div>

            <div class="mt-auto pt-6 border-t border-zinc-200 dark:border-zinc-700 flex items-center justify-between">
              <t-button v-if="currentStep > 0 && currentStep < 5" theme="default" @click="prevStep">{{ $t('上一步') }}</t-button>
              <div v-else></div>
              <div v-if="currentStep < 4" class="flex items-center gap-3">
                <t-button
                  v-if="currentStep === 1 && isUploading"
                  theme="danger"
                  variant="outline"
                  type="button"
                  @click="cancelCurrentUpload"
                  >{{ $t('取消上传') }}</t-button
                >
                <t-button theme="primary" type="button" @click="nextStep">{{ $t('下一步') }}</t-button>
              </div>
              <t-button v-if="currentStep === 4" theme="primary" type="submit" :loading="isSubmitting"
                >{{ $t('提交创建') }}</t-button
              >
            </div>
          </t-form>
        </div>

        <div v-if="isCreating || isFailed" class="h-full flex flex-col items-center justify-center py-8 list-item-anim">
          <div class="text-lg font-bold text-[var(--td-text-color-primary)] mb-2 tracking-tight">
            {{ isFailed ? $t('实例部署已中止 / 失败 ({0})', [createdServerId]) : $t('正在创建实例 ({0})', [createdServerId]) }}
          </div>
          <p class="text-sm text-[var(--td-text-color-secondary)] mb-6">
            {{ isFailed ? $t('任务已结束，您可以查看下方日志详情或点击按钮重新配置') : $t('请勿关闭此页面，创建过程可能需要几分钟...') }}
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
            <t-button v-if="isCreating" theme="danger" variant="outline" @click="handleCancelCreation" :loading="isCanceling"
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
            {{ $t('服务器 ({0}) 已创建成功', [createdServerId]) }}
          </div>

          <div class="text-sm text-[var(--td-text-color-secondary)] leading-[22px] !my-2 !mb-8">
            {{ $t('你现在可以去服务器列表启动它了') }}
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
