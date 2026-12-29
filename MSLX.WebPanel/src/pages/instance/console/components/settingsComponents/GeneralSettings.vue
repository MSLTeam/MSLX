<script setup lang="ts">
import { locale, t } from '@/i18n';
import { confirmNodeAction } from '@/utils/nodeDialog';
import { ref, onMounted, watch, nextTick, onUnmounted, computed } from 'vue';
import { useInstanceSettingsTarget } from '../instanceSettingsTarget';
import {
  MessagePlugin,
  type FormRules,
  type FormInstanceFunctions,
  NotifyPlugin,
} from 'tdesign-vue-next';
import { HubConnection, HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { getHubUrl, getHubOptions } from '@/utils/hub';
import { useUserStore, useTunnelsStore, useTaskStore } from '@/store';
import { LockOnIcon, LockOffIcon } from 'tdesign-icons-vue-next';

// API
import { getInstanceList, getInstanceSettings, postInstanceSettings } from '@/api/instance';
import { getJavaVersionList } from '@/api/mslapi/java';
import { getLocalJavaList } from '@/api/localJava';
import { initUpload, uploadChunk, finishUpload, deleteUpload } from '@/api/files';
import { type UpdateInstanceModel } from '@/api/model/instance';

// 组件
import ServerCoreSelector from '@/pages/instance/createInstance/components/ServerCoreSelector.vue';
import DockerImageSelector from '@/components/docker-image-selector/index.vue';

const { instanceId, nodeId, isCurrent } = useInstanceSettingsTarget();
const userStore = useUserStore();
const tunnelsStore = useTunnelsStore();

const savedTags = ref<string[]>();
const tags = ref<string[]>([]);
const knownTags = ref<string[]>([]);
const tagInputValue = ref('');
const tagOptions = computed(() =>
  [...new Set([...knownTags.value, ...tags.value])].map((tag) => ({ label: tag, value: tag })),
);
const addTag = (value: string) => {
  const tag = value.trim();
  if (tag && !tags.value.includes(tag)) tags.value = [...tags.value, tag];
  tagInputValue.value = '';
};

const emits = defineEmits<{
  (_e: 'success'): void;
  (_e: 'saved'): void;
}>();

const formRef = ref<FormInstanceFunctions | null>(null);
const loading = ref(false);
const submitting = ref(false);
const loaded = ref(false);

// 路径编辑状态
const isPathEditable = ref(false);

// 编码选项
const encodingOptions = [
  { label: 'UTF-8', value: 'utf-8' },
  { label: 'GBK', value: 'gbk' },
];

const fileEncodingOptions = [
  { label: 'UTF-8', value: 'utf-8' },
  { label: 'UTF-8 With BOM', value: 'utf-8-bom' },
  { label: 'GBK', value: 'gbk' },
];

const normalizeRelativeInstancePath = (value: string | undefined, defaultPath: string) => {
  const normalized = (value || defaultPath).trim().replace(/\\/g, '/');
  if (!normalized) return defaultPath;
  return normalized.replace(/\/+/g, '/').replace(/^\.\//, '');
};

const isSafeRelativeInstancePath = (value: string | undefined, defaultPath: string) => {
  const normalized = normalizeRelativeInstancePath(value, defaultPath);
  if (/^[a-zA-Z]:\//.test(normalized) || normalized.startsWith('/')) return false;
  return normalized.split('/').every((segment) => segment && segment !== '.' && segment !== '..');
};

const serverPropertiesPathRules: FormRules[string] = [
  {
    validator: (val: string) => isSafeRelativeInstancePath(val, 'server.properties'),
    message: t('server.properties 路径必须是实例目录内的相对路径'),
    trigger: 'blur',
  },
];

const pluginsPathRules: FormRules[string] = [
  {
    validator: (val: string) => isSafeRelativeInstancePath(val, 'plugins'),
    message: t('插件目录路径必须是实例目录内的相对路径'),
    trigger: 'blur',
  },
];

const modsPathRules: FormRules[string] = [
  {
    validator: (val: string) => isSafeRelativeInstancePath(val, 'mods'),
    message: t('模组目录路径必须是实例目录内的相对路径'),
    trigger: 'blur',
  },
];

const worldPathRules: FormRules[string] = [
  {
    validator: (val: string) => isSafeRelativeInstancePath(val, 'world'),
    message: t('地图目录路径必须是实例目录内的相对路径'),
    trigger: 'blur',
  },
];

const regionPathRules: FormRules[string] = [
  {
    validator: (val: string) => isSafeRelativeInstancePath(val, 'region'),
    message: t('Region 目录路径必须是地图目录内的相对路径'),
    trigger: 'blur',
  },
];

// 数据模型
const formData = ref<UpdateInstanceModel>({
  id: instanceId,
  name: '',
  base: '',
  java: '',
  core: '',
  minM: 1024,
  maxM: 4096,
  args: '',
  yggdrasilApiAddr: '',
  backupMaxCount: 20,
  backupDelay: 10,
  backupPath: 'MSLX://Backup/Instance',
  monitorPlayers: true,
  autoRestart: false,
  forceAutoRestart: true,
  ignoreEula: false,
  runOnStartup: false,
  inputEncoding: 'utf-8',
  outputEncoding: 'utf-8',
  fileEncoding: 'utf-8',
  serverPropertiesPath: 'server.properties',
  pluginsPath: 'plugins',
  modsPath: 'mods',
  worldPath: 'world',
  regionPath: 'region',
  coreUrl: '',
  coreSha256: '',
  coreFileKey: '',
  // ====== docker ======
  dockerImage: 'MSLX://DockerImage/Java/25',
  dockerWorkingDir: '/mslx-data',
  dockerVolumes: '',
  dockerEnvVars: '',
  dockerNetworkMode: 'bridge',
  dockerNetworkAlias: '',
  dockerPorts: '',
  dockerCpuPercentage: undefined,
  dockerCpuCores: '',
  dockerMaxMemoryMb: undefined,
  dockerMaxSwapMb: undefined,
  dockerMaxStorage: '',
  dockerUploadRate: '',
  dockerDownloadRate: '',
  dockerExtraArgs: '',
  dockerExtraHosts: '',
  expireTime: undefined,
  bindFrpId: '',
  rconMode: 'off',
});

// --- 内存单位转换 ---

const minUnit = ref('MB');
const maxUnit = ref('MB');
const unitOptions = [
  { label: 'MB', value: 'MB' },
  { label: 'GB', value: 'GB' },
];

// 计算属性
const minMComputed = computed({
  get: () => {
    if (minUnit.value === 'GB') {
      const val = formData.value.minM / 1024;
      // 读取时保留 2 位小数
      return Math.round(val * 100) / 100;
    }
    return formData.value.minM;
  },
  set: (val) => {
    formData.value.minM = minUnit.value === 'GB' ? Math.round(val * 1024) : val;
  },
});

const maxMComputed = computed({
  get: () => {
    if (maxUnit.value === 'GB') {
      const val = formData.value.maxM / 1024;
      return Math.round(val * 100) / 100;
    }
    return formData.value.maxM;
  },
  set: (val) => {
    formData.value.maxM = maxUnit.value === 'GB' ? Math.round(val * 1024) : val;
  },
});

// --- Java 逻辑 ---
const javaType = ref('custom');
const javaVersions = ref<{ label: string; value: string }[]>([]);
const localJavaVersions = ref<{ label: string; value: string }[]>([]);
const selectedJavaVersion = ref('');
const customJavaPath = ref('');

// --- MCDReforged 逻辑 ---
// MCDR 使用java=“none” 即自定义模式（或 docker-custom）
const mcdrPython = ref('python');
const initialized = ref(false); // 首次加载完成前不套用 MCDR 预设，避免覆盖已加载配置
const isMcdr = computed(
  () => javaType.value === 'mcdr' || javaType.value === 'mcdr-docker-java' || javaType.value === 'mcdr-docker-custom',
);
const isCustomLike = computed(
  () =>
    javaType.value === 'none' ||
    javaType.value === 'mcdr' ||
    javaType.value === 'mcdr-docker-java' ||
    javaType.value === 'mcdr-docker-custom',
);
// 仅 Java 模式才显示的区块(核心/内存/外置登录/强制UTF8)
const showJavaOnly = computed(() => {
  return (
    javaType.value === 'online' ||
    javaType.value === 'local' ||
    javaType.value === 'custom' ||
    javaType.value === 'env' ||
    javaType.value === 'docker-java'
  );
});
const mcdrLaunchCommand = computed(() => {
  const py = (mcdrPython.value || 'python').trim();
  const quoted = py.includes(' ') && !py.startsWith('"') ? `"${py}"` : py;
  return `${quoted} -m mcdreforged start`;
});

// 切换到 MCDR 模式时自动修改一些参数以适配
const applyMcdrDefaults = () => {
  formData.value.stopCommand = 'stop';
  formData.value.monitorPlayers = true;
  formData.value.inputEncoding = 'utf-8';
  formData.value.outputEncoding = 'utf-8';
  if (formData.value.serverPropertiesPath === 'server.properties')
    formData.value.serverPropertiesPath = 'server/server.properties';
  if (formData.value.pluginsPath === 'plugins') formData.value.pluginsPath = 'server/plugins';
  if (formData.value.modsPath === 'mods') formData.value.modsPath = 'server/mods';
  if (formData.value.worldPath === 'world') formData.value.worldPath = 'server/world';
};

// ====== Docker相关配置参数 ======
const expandedPanels = ref([]);
const isDockerMode = computed(() => {
  return (
    javaType.value === 'docker-java' ||
    javaType.value === 'docker-custom' ||
    javaType.value === 'mcdr-docker-java' ||
    javaType.value === 'mcdr-docker-custom'
  );
});

// 内置网络的 bridge, host, none 强制禁用网络别名
const isNetworkAliasDisabled = computed(() => {
  const mode = formData.value.dockerNetworkMode?.trim().toLowerCase() || 'bridge';
  return ['bridge', 'host', 'none'].includes(mode);
});

// 提取当前内置运行时伪协议中的 Java 版本号
const currentDockerJavaVersion = computed({
  get: () => {
    if (formData.value.dockerImage?.startsWith('MSLX://DockerImage/Java/')) {
      return formData.value.dockerImage.replace('MSLX://DockerImage/Java/', '');
    }
    return '21'; // 默认回显 21
  },
  set: (version) => {
    formData.value.dockerImage = `MSLX://DockerImage/Java/${version}`;
  },
});

// 容器内工作目录选择（默认 /mslx-data）
const isCustomWorkDir = ref(false);
watch(
  () => formData.value.dockerWorkingDir,
  (nv) => {
    isCustomWorkDir.value = nv !== '/mslx-data';
  },
);

// 端口映射解析器 (25565:25565/tcp -> [{host:'', container:'', protocol:'tcp'}])
const portList = ref<{ host: string; container: string; protocol: 'tcp' | 'udp' }[]>([]);
watch(
  () => formData.value.dockerPorts,
  (nv) => {
    if (!nv || nv === '0') {
      portList.value = [];
      return;
    }
    portList.value = nv.split(',').map((p) => {
      const [h, rest] = p.split(':');
      const [c, proto] = (rest || '').split('/');
      return {
        host: h || '',
        container: c || '',
        protocol: proto === 'udp' || proto === 'tcp' ? proto : 'tcp',
      };
    });
  },
  { immediate: true },
);

const networkMode = ref<'mapped' | 'host'>('mapped');
watch(
  () => formData.value.dockerPorts,
  (val) => {
    networkMode.value = val === '0' ? 'host' : 'mapped';
  },
  { immediate: true },
);
watch(networkMode, (val) => {
  if (val === 'host') {
    formData.value.dockerPorts = '0';
  } else {
    if (formData.value.dockerPorts === '0') {
      formData.value.dockerPorts = '25565:25565/tcp';
    }
  }
});

const updatePortsString = () => {
  formData.value.dockerPorts = portList.value
    .filter((p) => p.host && p.container)
    .map((p) => `${p.host.trim()}:${p.container.trim()}/${p.protocol}`)
    .join(',');
};

const addPortRow = () => {
  portList.value.push({ host: '', container: '', protocol: 'tcp' });
};

const removePortRow = (index: number) => {
  portList.value.splice(index, 1);
  updatePortsString();
};

// 目录挂载解析器 (/a:/b -> [{host:'', container:''}])
const volumeList = ref<{ host: string; container: string }[]>([]);
watch(
  () => formData.value.dockerVolumes,
  (nv) => {
    if (!nv) {
      volumeList.value = [];
      return;
    }
    volumeList.value = nv.split(',').map((v) => {
      const [h, c] = v.split(':');
      return { host: h || '', container: c || '' };
    });
  },
  { immediate: true },
);

const updateVolumesString = () => {
  formData.value.dockerVolumes = volumeList.value
    .filter((v) => v.host && v.container)
    .map((v) => `${v.host}:${v.container}`)
    .join(',');
};
const addVolumeRow = () => {
  volumeList.value.push({ host: '', container: '' });
};
const removeVolumeRow = (index: number) => {
  volumeList.value.splice(index, 1);
  updateVolumesString();
};

// 环境变量列表解析器 (A=1 -> [{key:'', value:''}])
const envList = ref<{ key: string; value: string }[]>([]);
watch(
  () => formData.value.dockerEnvVars,
  (nv) => {
    if (!nv) {
      envList.value = [];
      return;
    }
    envList.value = nv.split(',').map((e) => {
      const [k, v] = e.split('=');
      return { key: k || '', value: v || '' };
    });
  },
  { immediate: true },
);

const updateEnvString = () => {
  formData.value.dockerEnvVars = envList.value
    .filter((e) => e.key)
    .map((e) => `${e.key}=${e.value}`)
    .join(',');
};
const addEnvRow = () => {
  envList.value.push({ key: '', value: '' });
};
const removeEnvRow = (index: number) => {
  envList.value.splice(index, 1);
  updateEnvString();
};

// 额外 Hosts 列表解析器 (host.internal:127.0.0.1 -> [{domain:'', ip:''}])
const hostList = ref<{ domain: string; ip: string }[]>([]);
watch(
  () => formData.value.dockerExtraHosts,
  (nv) => {
    if (!nv) {
      hostList.value = [];
      return;
    }
    hostList.value = nv.split(',').map((h) => {
      const [d, i] = h.split(':');
      return { domain: d || '', ip: i || '' };
    });
  },
  { immediate: true },
);

const updateHostsString = () => {
  formData.value.dockerExtraHosts = hostList.value
    .filter((h) => h.domain && h.ip)
    .map((h) => `${h.domain}:${h.ip}`)
    .join(',');
};
const addHostRow = () => {
  hostList.value.push({ domain: '', ip: '' });
};
const removeHostRow = (index: number) => {
  hostList.value.splice(index, 1);
  updateHostsString();
};

watch(
  () => formData.value.dockerPorts,
  (newPorts) => {
    if (newPorts === '0') {
      formData.value.dockerNetworkMode = 'host';
      formData.value.dockerNetworkAlias = ''; // host 模式下强制清空别名
    } else if (formData.value.dockerNetworkMode === 'host') {
      formData.value.dockerNetworkMode = 'bridge';
    }
  },
);

// docker end~

// frp 绑定
const frpInputType = ref<'select' | 'manual'>('select');

const frpOptions = computed(() => {
  return tunnelsStore.frpList.map((item) => ({
    label: `[ID: ${item.id}] ${item.name} (${item.configType})`,
    value: item.id.toString(),
  }));
});

const bindFrpIdArray = computed({
  get: () => {
    if (!formData.value.bindFrpId) return [];
    return formData.value.bindFrpId
      .split(',')
      .map((s) => s.trim())
      .filter(Boolean);
  },
  set: (val: string[]) => {
    formData.value.bindFrpId = val.join(',');
  },
});

// 前端规则拦截定义
const bindFrpIdRules: FormRules[string] = [
  {
    validator: (val: string) => {
      if (!val) return true; // 允许留空不绑定
      const ids = val.split(',');
      return ids.every((id) => /^[0-9]{8}$/.test(id.trim()));
    },
    message: t('绑定的 FRP ID 必须是 8 位数字，多个请用英文逗号隔开'),
    trigger: 'blur',
  },
];

const fetchJavaVersions = async (force = false) => {
  try {
    if (force) MessagePlugin.info(t('正在扫描 Java 环境...'));
    const res = await getJavaVersionList(
      userStore.userInfo.systemInfo.osType.toLowerCase().replace('os', ''),
      userStore.userInfo.systemInfo.osArchitecture.toLowerCase(),
    );
    if (res && Array.isArray(res)) {
      javaVersions.value = res.map((v) => ({ label: t('Java {0} (在线)', [v]), value: v }));
    }
    const locals = await getLocalJavaList(force);
    localJavaVersions.value = locals.map((v) => ({
      label: `Java ${v.version} (${v.path})`,
      value: v.path,
    }));
    if (force) MessagePlugin.success(t('刷新成功'));
  } catch (e: any) {
    console.error(e);
  }
};

// 监听 Java 类型变化
watch([javaType, selectedJavaVersion, customJavaPath], ([type, ver, path]) => {
  if (type === 'none' || type === 'mcdr') formData.value.java = 'none';
  else if (type === 'env') formData.value.java = 'java';
  else if (type === 'docker-java' || type === 'docker-custom') formData.value.java = type;
  else if (type === 'mcdr-docker-java' || type === 'mcdr-docker-custom') formData.value.java = 'docker-custom';
  else if (type === 'custom' || type === 'local') formData.value.java = path;
  else if (type === 'online') formData.value.java = ver ? `MSLX://Java/${ver}` : '';
});

// MCDR 输出完整启动指令到args
watch([javaType, mcdrPython], ([type]) => {
  if (type === 'mcdr' || type === 'mcdr-docker-java' || type === 'mcdr-docker-custom') {
    formData.value.args = mcdrLaunchCommand.value;
  }
});

// 切换到MCDR时配置参数
watch(javaType, (nv, ov) => {
  if (
    initialized.value &&
    (nv === 'mcdr' || nv === 'mcdr-docker-java' || nv === 'mcdr-docker-custom') &&
    !ov?.startsWith('mcdr')
  ) {
    applyMcdrDefaults();
  }
});

// --- 备份路径逻辑 ---
const backupLocationType = ref('MSLX://Backup/Instance');
const customBackupPath = ref('');

watch([backupLocationType, customBackupPath], ([type, customVal]) => {
  if (type === 'custom') {
    formData.value.backupPath = customVal;
  } else {
    formData.value.backupPath = type;
  }
});


// --- RCON 逻辑 ---
const rconSelectType = ref('off');
const customRcon = ref("");
const rconOptions = [
  { label: t('关闭'), value: 'off' },
  { label: t('MC模式'), value: 'mc' },
  { label: t('自定义通讯'), value: 'custom' },
];

const consoleSlashOptions = [
  { label: t('自动识别'), value: 'auto' },
  { label: t('原样发送'), value: 'preserve' },
  { label: t('去掉单个 /'), value: 'strip' },
];

watch([rconSelectType, customRcon], ([type, val]) => {
  if (type === 'custom') {
    formData.value.rconMode = val;
  } else {
    formData.value.rconMode = type;
  }
});

// --- 外置登录逻辑 ---
const authSelectType = ref('');
const customAuthUrl = ref('');
const authOptions = [
  { label: t('官方/离线模式 (无)'), value: 'none' },
  { label: t('MSL 统一身份验证 (MSL Skin)'), value: 'https://skin.mslmc.net/api/yggdrasil' },
  { label: 'LittleSkin', value: 'https://littleskin.cn/api/yggdrasil' },
  { label: t('自定义服务器'), value: 'custom' },
];

watch([authSelectType, customAuthUrl], ([type, url]) => {
  if (type === 'none') {
    formData.value.yggdrasilApiAddr = '';
  } else if (type === 'custom') {
    formData.value.yggdrasilApiAddr = url;
  } else {
    formData.value.yggdrasilApiAddr = type;
  }
});

// --- 核心更新逻辑 ---
const showCoreTools = ref(false);
const showCoreSelector = ref(false);
const uploadInputRef = ref<HTMLInputElement | null>(null);
const isUploading = ref(false);
const uploadProgress = ref(0);
const uploadedFileName = ref('');

const onCoreSelected = (data: { core: string; version: string; url: string; sha256: string; filename: string }) => {
  formData.value.core = data.filename;
  formData.value.coreUrl = data.url;
  formData.value.coreSha256 = data.sha256;
  formData.value.coreFileKey = '';
  showCoreTools.value = false;
  MessagePlugin.success(t('已选择核心: {0}，保存后将自动下载', [data.filename]));
};

const triggerFileSelect = () => uploadInputRef.value?.click();
const onFileChange = async (event: Event) => {
  const input = event.target as HTMLInputElement;
  if (!input.files?.length || !isCurrent()) return;
  const file = input.files[0];

  if (formData.value.coreFileKey) {
    try {
      await deleteUpload(formData.value.coreFileKey, nodeId);
    } catch {
      console.error('删除上传失败');
    }
  }

  if (!isCurrent()) return;
  uploadedFileName.value = file.name;
  isUploading.value = true;
  uploadProgress.value = 0;

  try {
    const initRes = await initUpload(nodeId);
    const uploadId = (initRes as any).uploadId;
    const chunkSize = 5 * 1024 * 1024;
    const totalChunks = Math.ceil(file.size / chunkSize);

    for (let i = 0; i < totalChunks; i++) {
      if (!isCurrent()) return;
      const chunk = file.slice(i * chunkSize, Math.min(file.size, (i + 1) * chunkSize));
      await uploadChunk(uploadId, i, chunk);
      uploadProgress.value = Math.floor(((i + 1) / totalChunks) * 100);
    }

    if (!isCurrent()) return;
    const finishRes = await finishUpload(uploadId, totalChunks);
    if (!isCurrent()) return;
    formData.value.coreFileKey = (finishRes as any).uploadId;
    formData.value.core = file.name;
    formData.value.coreUrl = '';

    MessagePlugin.success(t('文件上传就绪，保存后生效'));
    showCoreTools.value = false;
  } catch (e: any) {
    MessagePlugin.error(t('上传失败: {0}', [e.message]));
  } finally {
    isUploading.value = false;
    input.value = '';
  }
};

// 路径修改
const togglePathEdit = () => {
  if (!isPathEditable.value) {
    NotifyPlugin.warning({
      title: t('风险操作'),
      content: t('修改实例路径会导致面板无法找到原有文件。请确保您已手动移动了文件，或您明确知道自己在做什么。'),
      duration: 5000,
      closeBtn: true,
    });
  }
  isPathEditable.value = !isPathEditable.value;
};

// --- 提交与 SignalR ---
const showProgressDialog = ref(false);
const progressPercent = ref(0);
const progressLogs = ref<{ time: string; msg: string }[]>([]);
const hubConnection = ref<HubConnection | null>(null);

// 动态计算校验规则
const rules = computed<FormRules>(() => {
  // 自定义命令 / MCDR 模式，跳过核心和内存的校验
  if (isCustomLike.value) {
    return {
      name: [{ required: true, message: t('服务器名称不能为空'), trigger: 'blur' }],
      base: [{ required: true, message: t('基础路径不能为空'), trigger: 'blur' }],
      args: [{ required: true, message: t('自定义模式必须填写启动命令'), trigger: 'blur' }],
      serverPropertiesPath: serverPropertiesPathRules,
      bindFrpId: bindFrpIdRules,
      pluginsPath: pluginsPathRules,
      modsPath: modsPathRules,
      worldPath: worldPathRules,
      regionPath: regionPathRules,
      dockerWorkingDir: [
        { required: true, message: t('Docker 工作目录不能为空'), trigger: 'blur' },
        {
          validator: (val: string) => val.startsWith('/'),
          message: t('必须是容器内部绝对路径，以 / 开头'),
          trigger: 'blur',
        },
      ],
      dockerVolumes: [
        {
          pattern: /^([^:]+:[^:]+)(,[^:]+:[^:]+)*$/,
          message: t('格式不正确，应为 /宿主机路径:/容器内路径'),
          trigger: 'blur',
        },
      ],
      dockerEnvVars: [
        { pattern: /^([^=]+=[^,]*)(,[^=]+=[^,]*)*$/, message: t('格式不正确，应为 KEY=VALUE，逗号隔开'), trigger: 'blur' },
      ],
      dockerPorts: [
        {
          pattern: /^(0|^([0-9]+:[0-9]+)(,[0-9]+:[0-9]+)*)$/,
          message: t('格式应为 0 或 宿主机端口:容器端口'),
          trigger: 'blur',
        },
      ],
      dockerCpuCores: [{ pattern: /^[0-9,-]+$/, message: t('仅支持数字、逗号或连字符，如 0-3'), trigger: 'blur' }],
      dockerMaxStorage: [{ pattern: /^[0-9]+[gGmMkK]$/, message: t('格式不正确，如 10g 或 500m'), trigger: 'blur' }],
      expireTime: [{ date: true, message: t('请输入正确的日期格式'), trigger: 'change' }],
    };
  }

  return {
    name: [{ required: true, message: t('服务器名称不能为空'), trigger: 'blur' }],
    base: [{ required: true, message: t('基础路径不能为空'), trigger: 'blur' }],
    java: [{ required: true, message: t('Java 环境不能为空'), trigger: 'change' }],
    core: [{ required: true, message: t('核心文件名不能为空'), trigger: 'change' }],
    minM: [{ required: true, message: t('必填'), trigger: 'blur' }],
    maxM: [{ required: true, message: t('必填'), trigger: 'blur' }],
    serverPropertiesPath: serverPropertiesPathRules,
    bindFrpId: bindFrpIdRules,
    pluginsPath: pluginsPathRules,
    modsPath: modsPathRules,
    worldPath: worldPathRules,
    regionPath: regionPathRules,
    dockerWorkingDir: [
      { required: true, message: t('Docker 工作目录不能为空'), trigger: 'blur' },
      {
        validator: (val: string) => val.startsWith('/'),
        message: t('必须是容器内部绝对路径，以 / 开头'),
        trigger: 'blur',
      },
    ],
    dockerVolumes: [
      {
        pattern: /^([^:]+:[^:]+)(,[^:]+:[^:]+)*$/,
        message: t('格式不正确，应为 /宿主机路径:/容器内路径'),
        trigger: 'blur',
      },
    ],
    dockerEnvVars: [
      { pattern: /^([^=]+=[^,]*)(,[^=]+=[^,]*)*$/, message: t('格式不正确，应为 KEY=VALUE，逗号隔开'), trigger: 'blur' },
    ],
    dockerPorts: [
      {
        pattern: /^(0|^([0-9]+:[0-9]+)(,[0-9]+:[0-9]+)*)$/,
        message: t('格式应为 0 或 宿主机端口:容器端口'),
        trigger: 'blur',
      },
    ],
    dockerCpuCores: [{ pattern: /^[0-9,-]+$/, message: t('仅支持数字、逗号或连字符，如 0-3'), trigger: 'blur' }],
    dockerMaxStorage: [{ pattern: /^[0-9]+[gGmMkK]$/, message: t('格式不正确，如 10g 或 500m'), trigger: 'blur' }],
    expireTime: [{ date: true, message: t('请输入正确的日期格式'), trigger: 'change' }],
  };
});

const initData = async () => {
  if (!isCurrent() || loading.value) return;
  loading.value = true;
  loaded.value = false;
  initialized.value = false;
  try {
    await fetchJavaVersions();
    if (!isCurrent()) return;
    await tunnelsStore.getTunnels();
    if (!isCurrent()) return;
    const { tags: instanceTags, ...res } = await getInstanceSettings(instanceId, nodeId);
    if (!isCurrent()) return;
    savedTags.value = instanceTags;
    tags.value = [...(instanceTags ?? [])];
    tagInputValue.value = '';
    if (instanceTags && userStore.isAdmin) {
      void getInstanceList(nodeId).then((items) => {
        if (isCurrent()) knownTags.value = items.flatMap((item) => item.tags ?? []);
      }).catch(() => {
        // The tag field still accepts new values without suggestions.
      });
    }
    formData.value = {
      ...formData.value,
      ...res,
      id: instanceId,
      bindFrpId: res.bindFrpId || '',
      coreUrl: '',
      coreFileKey: '',
      coreSha256: '',
      serverPropertiesPath: normalizeRelativeInstancePath(res.serverPropertiesPath, 'server.properties'),
      pluginsPath: normalizeRelativeInstancePath(res.pluginsPath, 'plugins'),
      modsPath: normalizeRelativeInstancePath(res.modsPath, 'mods'),
      worldPath: normalizeRelativeInstancePath(res.worldPath, 'world'),
      regionPath: normalizeRelativeInstancePath(res.regionPath, 'region'),
    };
    // 旧版守护进程不返回此字段，重新加载时也不能沿用上次的选择。
    if (!Object.hasOwn(res, 'consoleSlashMode')) delete formData.value.consoleSlashMode;
    else formData.value.consoleSlashMode ??= 'auto';

    // 判断内存单位
    minUnit.value = res.minM > 0 && res.minM % 1024 === 0 ? 'GB' : 'MB';
    maxUnit.value = res.maxM > 0 && res.maxM % 1024 === 0 ? 'GB' : 'MB';

    isPathEditable.value = false;

    // 解析 Java 类型
    if ((res.args ?? '').includes('mcdreforged')) {
      if (res.java === 'docker-java' || res.java === 'docker-custom') {
        const isPreset = res.dockerImage?.startsWith('MSLX://DockerImage/Java/') || !res.dockerImage;
        javaType.value = isPreset ? 'mcdr-docker-java' : 'mcdr-docker-custom';
      } else {
        javaType.value = 'mcdr';
      }
      const m = (res.args ?? '').match(/^\s*"?([^"]+?)"?\s+-m\s+mcdreforged/);
      mcdrPython.value = m ? m[1].trim() : 'python';
    } else if (res.java === 'docker-java' || res.java === 'docker-custom') {
      javaType.value = res.java;
    } else if (res.java === 'none') {
      javaType.value = 'none';
    } else if (res.java === 'java') {
      javaType.value = 'env';
    } else if (res.java.startsWith('MSLX://Java/')) {
      javaType.value = 'online';
      selectedJavaVersion.value = res.java.replace('MSLX://Java/', '');
    } else {
      const inLocal = localJavaVersions.value.find((v) => v.value === res.java);
      javaType.value = inLocal ? 'local' : 'custom';
      customJavaPath.value = res.java;
    }

    // 解析备份路径
    const bPath = res.backupPath;
    if (bPath === 'MSLX://Backup/Instance' || bPath === 'MSLX://Backup/Data') {
      backupLocationType.value = bPath;
    } else {
      backupLocationType.value = 'custom';
      customBackupPath.value = bPath;
    }

    // 解析 RCON
    const rm = res.rconMode;
    if (!rm || rm === 'off') {
      rconSelectType.value = 'off';
    } else if (rm === 'mc') {
      rconSelectType.value = 'mc';
    } else {
      rconSelectType.value = 'custom';
      customRcon.value = rm;
    }

    // 解析外置登录
    const authUrl = res.yggdrasilApiAddr;
    if (!authUrl) {
      authSelectType.value = 'none';
    } else if (authUrl === 'https://skin.mslmc.net/api/yggdrasil') {
      authSelectType.value = 'https://skin.mslmc.net/api/yggdrasil';
    } else if (authUrl === 'https://littleskin.cn/api/yggdrasil') {
      authSelectType.value = 'https://littleskin.cn/api/yggdrasil';
    } else {
      authSelectType.value = 'custom';
      customAuthUrl.value = authUrl;
    }
    loaded.value = true;
  } catch (e: any) {
    if (isCurrent()) {
      MessagePlugin.error(t('获取配置失败: {0}', [e.message]));
    }
  } finally {
    loading.value = false;
    initialized.value = true;
  }
};

onMounted(initData);

const onSubmit = async () => {
  if (!loaded.value || submitting.value || !isCurrent()) return;
  const result = await formRef.value?.validate();
  if (result !== true || !isCurrent()) return;

  formData.value.serverPropertiesPath = normalizeRelativeInstancePath(
    formData.value.serverPropertiesPath,
    'server.properties',
  );
  formData.value.pluginsPath = normalizeRelativeInstancePath(formData.value.pluginsPath, 'plugins');
  formData.value.modsPath = normalizeRelativeInstancePath(formData.value.modsPath, 'mods');
  formData.value.worldPath = normalizeRelativeInstancePath(formData.value.worldPath, 'world');
  formData.value.regionPath = normalizeRelativeInstancePath(formData.value.regionPath, 'region');

  // 自定义 / MCDR 模式下，不需要检查核心变更
  if (!isCustomLike.value) {
    const isChangingCore = !!formData.value.coreUrl || !!formData.value.coreFileKey;
    if (isChangingCore) {
      const confirm = await new Promise((resolve) => {
        const dialog = confirmNodeAction({
          header: t('确认变更核心文件?'),
          body: t('检测到您上传或选择了新的核心文件，这将覆盖服务器现有的部署。'),
          theme: 'warning',
          onConfirm: () => {
            dialog.hide();
            resolve(true);
          },
          onClose: () => {
            dialog.hide();
            resolve(false);
          },
        });
      });
      if (!confirm || !isCurrent()) return;
    }
  }

  // 处理自定义 / MCDR 模式的magic number
  if (isCustomLike.value) {
    formData.value.core = 'none';
    formData.value.minM = 1027; // magic number
    formData.value.maxM = 1102; // magic number
    formData.value.java = 'none';
    // 清空下载参数
    formData.value.coreUrl = '';
    formData.value.coreFileKey = '';
    formData.value.coreSha256 = '';
    // MCDR确定启动指令
    if (isMcdr.value) {
      formData.value.args = mcdrLaunchCommand.value;
    }
  }
  if (
    javaType.value === 'docker-java' ||
    javaType.value === 'docker-custom' ||
    javaType.value === 'mcdr-docker-java' ||
    javaType.value === 'mcdr-docker-custom'
  ) {
    formData.value.java = javaType.value === 'docker-java' ? 'docker-java' : 'docker-custom';
  } else if (javaType.value === 'mcdr') {
    formData.value.java = 'none';
  }
  submitting.value = true;
  try {
    const nextTags = [...new Set(tags.value.map((tag) => tag.trim()).filter(Boolean))];
    const previousTags = savedTags.value;
    const changed = previousTags && (
      nextTags.length !== previousTags.length || nextTags.some((tag) => !previousTags.includes(tag))
    );
    const res = await postInstanceSettings({ ...formData.value, tags: changed ? nextTags : undefined }, nodeId);
    if (!isCurrent()) return;
    const needListen = (res as any).data?.needListen ?? (res as any).needListen;

    if (needListen) {
      useTaskStore().fetchTasks();
      startSignalRListening();
    } else {
      MessagePlugin.success(t('配置已保存'));
      submitting.value = false;
      await initData();
      if (isCurrent()) {
        emits('success');
        emits('saved');
      }
    }
  } catch (e: any) {
    if (isCurrent()) MessagePlugin.error(e.message || t('保存失败'));
    submitting.value = false;
  }
};

const startSignalRListening = async () => {
  showProgressDialog.value = true;
  progressPercent.value = 0;
  progressLogs.value = [];

  const hubUrlStr = getHubUrl('/api/hubs/updateProgressHub', nodeId);

  hubConnection.value = new HubConnectionBuilder()
    .withUrl(hubUrlStr, getHubOptions(hubUrlStr))
    .configureLogging(LogLevel.None)
    .build();

  hubConnection.value.on('UpdateStatus', (msg: string, prog: number, isErr: boolean) => {
    if (!isCurrent()) return;
    progressLogs.value.push({ time: new Date().toLocaleTimeString(locale), msg: isErr ? t('[错误] {0}', [msg]) : msg });
    nextTick(() => {
      const div = document.getElementById('update-log-box');
      if (div) div.scrollTop = div.scrollHeight;
    });
    if (prog >= 0) progressPercent.value = Number(prog.toFixed(1));
    if (prog === 100) {
      MessagePlugin.success(t('更新完成'));
      closeSignalR(true);
    } else if (isErr || prog === -1) {
      // 错误不自动关闭
    }
  });

  try {
    await hubConnection.value.start();
    if (isCurrent()) await hubConnection.value.invoke('JoinGroup', instanceId.toString());
  } catch {
    progressLogs.value.push({ time: '-', msg: t('连接失败') });
  }
};

const closeSignalR = (success = false) => {
  hubConnection.value?.stop();
  setTimeout(async () => {
    if (!isCurrent()) return;
    showProgressDialog.value = false;
    submitting.value = false;
    if (success) {
      await initData();
      if (isCurrent()) {
        emits('success');
        emits('saved');
      }
    }
  }, 1000);
};

onUnmounted(() => {
  hubConnection.value?.stop();
});
</script>

<template>
  <div class="flex flex-col mx-auto w-full relative">
    <t-loading :loading="loading" show-overlay>
      <t-form
        ref="formRef"
        :disabled="!userStore.isAdmin"
        :data="formData"
        :rules="rules"
        label-width="0"
        @submit="onSubmit"
      >
        <div
          class="flex items-center gap-2 mt-5 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
        >
          <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
          <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('基础设置') }}</h2>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('服务器名称') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('在面板列表中显示的别名，支持中文') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex items-center">
            <t-input v-model="formData.name" :placeholder="$t('请输入名称')" class="w-full" />
          </div>
        </div>

        <div
          v-if="savedTags !== undefined"
          role="group"
          aria-labelledby="instance-settings-tags-label"
          aria-describedby="instance-settings-tags-help"
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0">
            <span id="instance-settings-tags-label" class="text-sm font-medium text-[var(--td-text-color-primary)]">{{ $t('分类标签') }}</span>
            <p id="instance-settings-tags-help" class="text-xs text-[var(--td-text-color-secondary)] mt-1">
              {{ $t('选择已有标签，或输入新标签后按回车添加。') }}
            </p>
          </div>
          <div class="w-full md:w-[340px] shrink-0">
            <t-select
              v-model="tags"
              v-model:input-value="tagInputValue"
              :options="tagOptions"
              :input-props="{ name: 'tags' }"
              multiple filterable creatable clearable
              :placeholder="$t('选择或输入标签')"
              @create="addTag"
            />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('实例路径') }}</div>
            <div
              class="text-xs mt-1 leading-relaxed"
              :class="isPathEditable ? 'text-amber-500' : 'text-[var(--td-text-color-secondary)]'"
            >
              {{ isPathEditable ? $t('警告：修改路径可能导致无法找到原文件') : $t('服务器文件的物理存储路径，非必要请勿修改') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex items-center">
            <t-input v-model="formData.base" :disabled="!isPathEditable" class="w-full">
              <template #suffix>
                <t-tooltip :content="isPathEditable ? $t('点击锁定') : $t('点击解锁编辑 (慎重)')">
                  <t-button
                    variant="text"
                    shape="square"
                    class="!rounded-md hover:!bg-zinc-100 dark:hover:!bg-zinc-800"
                    @click="togglePathEdit"
                  >
                    <template #icon>
                      <lock-off-icon v-if="isPathEditable" class="text-amber-500" />
                      <lock-on-icon v-else class="text-zinc-400" />
                    </template>
                  </t-button>
                </t-tooltip>
              </template>
            </t-input>
          </div>
        </div>

        <div
          class="flex items-center gap-2 mt-8 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
        >
          <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
          <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('运行模式') }}</h2>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('启动方式') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('选择使用 Java 启动 Minecraft，或使用自定义命令启动其他程序 (如 Bedrock, Python 等)，又或是使用Docker进行容器化。') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
            <t-select
              v-model="javaType"
              class="w-full"
              :options="[
                { label: $t('MSLX 在线下载 (Java)'), value: 'online' },
                { label: $t('使用本地版本 (Java)'), value: 'local' },
                { label: $t('自定义路径 (Java)'), value: 'custom' },
                { label: $t('环境变量 (Java)'), value: 'env' },
                { label: $t('Docker MSLX 内置运行时 (使用容器推荐这个)'), value: 'docker-java' },
                { label: $t('Docker 自定义容器'), value: 'docker-custom' },
                { label: $t('MCDReforged (MCDR - 本地原生)'), value: 'mcdr' },
                { label: $t('MCDReforged (MCDR - Docker 内置 Java 容器)'), value: 'mcdr-docker-java' },
                { label: $t('MCDReforged (MCDR - Docker 自定义容器)'), value: 'mcdr-docker-custom' },
                { label: $t('自定义命令 (无Java)'), value: 'none' },
              ]"
            />
            <div v-if="showJavaOnly" class="w-full">
              <t-select
                v-if="javaType === 'online'"
                v-model="selectedJavaVersion"
                :options="javaVersions"
                :placeholder="$t('请选择版本')"
                filterable
              />
              <t-select
                v-if="javaType === 'local'"
                v-model="customJavaPath"
                :options="localJavaVersions"
                :placeholder="$t('选择已识别的 Java')"
              />
              <t-input
                v-if="javaType === 'custom'"
                v-model="customJavaPath"
                :placeholder="$t('输入 java 可执行文件完整路径')"
              />
            </div>
            <div v-if="javaType === 'docker-java' || javaType === 'mcdr-docker-java'" class="w-full">
              <t-select
                v-model="currentDockerJavaVersion"
                :options="[
                  { label: $t('MSLX Docker镜像 [Java 8]'), value: '8' },
                  { label: $t('MSLX Docker镜像 [Java 11]'), value: '11' },
                  { label: $t('MSLX Docker镜像 [Java 17]'), value: '17' },
                  { label: $t('MSLX Docker镜像 [Java 21]'), value: '21' },
                  { label: $t('MSLX Docker镜像 [Java 25]'), value: '25' },
                ]"
                :placeholder="$t('请选择轻量容器内 Java 运行时版本')"
              />
            </div>
          </div>
        </div>

        <!-- MCDR：Python 命令 -->
        <div
          v-if="isMcdr"
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('MCDR 启动 (Python)') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('运行 MCDReforged 的 Python 命令或路径。真实服务端的 Java / 内存 / 核心请在') }}
              <code class="font-mono bg-zinc-100 dark:bg-zinc-800 px-1 rounded">config.yml</code> {{ $t('中配置。') }}
              <br />{{ $t('请确保下方路径指向') }}
              <code class="font-mono bg-zinc-100 dark:bg-zinc-800 px-1 rounded">server/</code> {{ $t('子目录。') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
            <t-input
              v-model="mcdrPython"
              :placeholder="$t('例如: python3 或 C:\\Python312\\python.exe')"
              class="w-full !font-mono"
            />
            <div class="text-[11px] text-zinc-400 break-all">
              {{ $t('实际启动命令:') }} <span class="font-mono text-[var(--color-primary)]">{{ mcdrLaunchCommand }}</span>
            </div>
          </div>
        </div>

        <!-- 启动命令 / JVM 参数 (非 MCDR) -->
        <div
          v-if="!isMcdr"
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
              {{ javaType === 'none' || javaType === 'docker-custom' ? $t('启动命令 (Command)') : $t('启动参数 (JVM Args)') }}
            </div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{
                javaType === 'none' || javaType === 'docker-custom'
                  ? $t('完全自定义的启动命令。程序将直接执行此段内容，不依赖 Java 环境。')
                  : $t('传递给 Java 的启动参数，如 GC 策略 (例如 -XX:+UseG1GC)')
              }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex items-center">
            <t-textarea
              v-model="formData.args"
              :autosize="{ minRows: 2, maxRows: 4 }"
              class="w-full"
              :placeholder="javaType === 'none' ? $t('例如: ./bedrock_server_x64') : $t('无特殊需求请留空')"
            />
          </div>
        </div>

        <template v-if="isDockerMode">
          <div
            class="flex items-center gap-2 mt-8 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
          >
            <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
            <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('Docker 容器设置') }}</h2>
          </div>

          <div
            class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
          >
            <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
              <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('容器基础镜像') }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                {{ $t('当前运行实例所绑定的底层镜像生态。') }}
              </div>
            </div>
            <div class="w-full md:w-[340px] shrink-0">
              <docker-image-selector
                v-model="formData.dockerImage"
                :disabled="javaType === 'docker-java'"
                :placeholder="$t('输入或选择本地镜像，如 eclipse-temurin:21-jre')"
                class="w-full"
              />
            </div>
          </div>

          <div
            class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
          >
            <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
              <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('外部网络端口放行') }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                {{ $t('将服务端口暴露给外界。切换为 Host 将共用物理机网络生态。格式为主机端口-容器端口。') }}
              </div>
            </div>
            <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
              <t-radio-group v-model="networkMode" variant="default-filled" class="w-full">
                <t-radio-button value="mapped">{{ $t('端口映射') }}</t-radio-button>
                <t-radio-button value="host">{{ $t('Host网络模式') }}</t-radio-button>
              </t-radio-group>

              <template v-if="networkMode === 'mapped'">
                <div
                  v-for="(item, idx) in portList"
                  :key="idx"
                  class="flex items-center gap-1.5 mt-1 bg-zinc-50 dark:bg-zinc-800/40 p-1.5 rounded-lg border border-zinc-200/50 dark:border-zinc-700/50"
                >
                  <!-- 宿主机端口 -->
                  <t-input
                    v-model="item.host"
                    size="small"
                    :placeholder="$t('宿主机端口')"
                    class="!font-mono text-xs flex-1 min-w-0"
                    @blur="updatePortsString"
                  />
                  <span class="text-zinc-400 font-bold shrink-0">:</span>
                  <!-- 容器端口 -->
                  <t-input
                    v-model="item.container"
                    size="small"
                    :placeholder="$t('容器端口')"
                    class="!font-mono text-xs flex-1 min-w-0"
                    @blur="updatePortsString"
                  />

                  <!-- 协议选择下拉框 -->
                  <t-select
                    v-model="item.protocol"
                    size="small"
                    class="!w-[72px] shrink-0"
                    :popup-props="{ overlayClassName: 'tdesign-demo-select__datepicker' }"
                    :clearable="false"
                    @change="updatePortsString"
                  >
                    <t-option label="UDP" value="udp" />
                    <t-option label="TCP" value="tcp" />
                  </t-select>

                  <!-- 删除按钮 -->
                  <t-button
                    variant="text"
                    theme="danger"
                    shape="square"
                    size="small"
                    class="shrink-0"
                    @click="removePortRow(idx)"
                  >
                    <template #icon><t-icon name="delete" /></template>
                  </t-button>
                </div>

                <t-button
                  dash
                  block
                  variant="outline"
                  size="small"
                  class="!rounded-lg text-xs mt-1"
                  @click="addPortRow"
                >
                  <template #icon><t-icon name="add" /></template>{{ $t('添加自定义映射端口') }}
                </t-button>
              </template>
            </div>
          </div>

          <div class="mt-4 px-1">
            <t-collapse v-model="expandedPanels" borderless class="!bg-transparent">
              <t-collapse-panel value="advanced-docker" :header="$t('Docker 容器高级参数选项 (网络、目录挂载与算力限额)')">
                <div class="flex flex-col mt-2">
                  <t-alert theme="info">
                    {{ $t('这里是Docker容器的高级配置，修改这里的配置时请您确保您知道您在做什么，否则不建议随意修改哦~') }}
                  </t-alert>
                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('容器工作目录') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('容器内部的数据挂载绝对目录，默认为') }}
                        <code class="font-mono bg-zinc-100 dark:bg-zinc-800 px-1 rounded">/mslx-data</code>。
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
                      <t-radio-group v-model="isCustomWorkDir" variant="default-filled" class="w-full">
                        <t-radio-button :value="false">{{ $t('默认 (/mslx-data)') }}</t-radio-button>
                        <t-radio-button :value="true">{{ $t('自定义路径') }}</t-radio-button>
                      </t-radio-group>
                      <t-input
                        v-if="isCustomWorkDir"
                        v-model="formData.dockerWorkingDir"
                        :placeholder="$t('必须以 / 开头，例如 /my-server')"
                        class="w-full !font-mono"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('Docker 网络拓扑模式') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('容器加入的虚拟网桥群。bridge / host / 自定义网络。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input
                        v-model="formData.dockerNetworkMode"
                        :disabled="formData.dockerPorts === '0'"
                        :placeholder="$t('如 bridge 或 mslx-net')"
                        class="w-full"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('内网集群服务解析别名') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('自定义隔离局域网内的通用容器代号，原生标准网桥下不可配置。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input
                        v-model="formData.dockerNetworkAlias"
                        :disabled="isNetworkAliasDisabled"
                        :placeholder="isNetworkAliasDisabled ? $t('当前公共网桥拓扑下无法开启') : $t('输入微服务局域网别名')"
                        class="w-full"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('数据卷高级映射目录') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('服务器数据已默认隔离挂载，此处用于添加额外的外部宿主机数据卷。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
                      <div
                        v-for="(item, idx) in volumeList"
                        :key="idx"
                        class="flex items-center gap-1.5 bg-zinc-50 dark:bg-zinc-800/40 p-1.5 rounded-lg border border-zinc-200/50 dark:border-zinc-700/50"
                      >
                        <t-input
                          v-model="item.host"
                          size="small"
                          :placeholder="$t('宿主机绝对路径')"
                          class="!font-mono text-xs flex-1"
                          @blur="updateVolumesString"
                        />
                        <span class="text-zinc-400 font-bold">:</span>
                        <t-input
                          v-model="item.container"
                          size="small"
                          :placeholder="$t('容器内部绝对路径')"
                          class="!font-mono text-xs flex-1"
                          @blur="updateVolumesString"
                        />
                        <t-button
                          variant="text"
                          theme="danger"
                          shape="square"
                          size="small"
                          @click="removeVolumeRow(idx)"
                        >
                          <template #icon><t-icon name="delete" /></template>
                        </t-button>
                      </div>
                      <t-button
                        dash
                        block
                        variant="outline"
                        size="small"
                        class="!rounded-lg text-xs"
                        @click="addVolumeRow"
                      >
                        <template #icon><t-icon name="add" /></template>{{ $t('追加新数据挂载卷') }}
                      </t-button>
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('容器 CPU 算力分配上限') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('限额本实例能调用的最高核心总比例。不设代表享用全额宿主机算力。允许使用1个核心为100%，2个核心为200%，以此类推。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input-number
                        v-model="formData.dockerCpuPercentage"
                        :min="1"
                        :max="100"
                        :placeholder="$t('未设置代表不限制')"
                        suffix="%"
                        class="w-full"
                        theme="column"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('核定绑定的物理 CPU 核心 (Cpuset)') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('将容器绑定在特定的硬件线程上运行，例如指定') }} <code class="font-mono text-xs">0,1</code> {{ $t('或范围') }}
                        <code class="font-mono text-xs">0-3</code>。
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input
                        v-model="formData.dockerCpuCores"
                        :placeholder="$t('不绑核请留空，例如 0-2')"
                        class="w-full !font-mono"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('容器物理外部边界内存限制') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('Cgroups 物理内存封顶值。需大于 JVM 最大 Xmx。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input-number
                        v-model="formData.dockerMaxMemoryMb"
                        :min="4"
                        :placeholder="$t('无限制')"
                        suffix="MB"
                        class="w-full"
                        theme="column"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('容器虚拟交换空间限制') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('允许容器爆内存时向外部磁盘借用的虚拟内存最大空间。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input-number
                        v-model="formData.dockerMaxSwapMb"
                        :min="0"
                        :placeholder="$t('无限制')"
                        suffix="MB"
                        class="w-full"
                        theme="column"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('容器磁盘容量上限限制') }} <b>{{ $t('(仅Linux)') }}</b>
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('强行截断当前容器内部最大可膨胀的物理空间，如') }} <code class="font-mono text-xs">15g</code>{{ $t('。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input
                        v-model="formData.dockerMaxStorage"
                        :placeholder="$t('未设置代表不限制空间，例如 20g')"
                        class="w-full !font-mono"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('网络出口最高上传吞吐限速') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('限制本实例的最高网络实时上传速率，支持格式如') }} <code class="font-mono text-xs">500k</code>{{ $t('、') }}<code
                          class="font-mono text-xs"
                          >500kb</code
                        >{{ $t('、') }}<code class="font-mono text-xs">2mb</code> {{ $t('或') }} <code class="font-mono text-xs">2mbps</code>{{ $t('。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input
                        v-model="formData.dockerUploadRate"
                        :placeholder="$t('留空不限制，例如 5mb')"
                        class="w-full !font-mono"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('网络入口最高下载吞吐限速') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('限制该实例下载资产时的实时网络带宽上限，格式同上。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input
                        v-model="formData.dockerDownloadRate"
                        :placeholder="$t('留空不限制，例如 10mb')"
                        class="w-full !font-mono"
                      />
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('容器基础环境变量') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('为开服沙盒内置的环境注入，如指定时区或注入自定义密钥。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
                      <div
                        v-for="(item, idx) in envList"
                        :key="idx"
                        class="flex items-center gap-1.5 bg-zinc-50 dark:bg-zinc-800/40 p-1.5 rounded-lg border border-zinc-200/50 dark:border-zinc-700/50"
                      >
                        <t-input
                          v-model="item.key"
                          size="small"
                          placeholder="KEY"
                          class="!font-mono text-xs flex-1"
                          @blur="updateEnvString"
                        />
                        <span class="text-zinc-400 font-bold">=</span>
                        <t-input
                          v-model="item.value"
                          size="small"
                          placeholder="VALUE"
                          class="!font-mono text-xs flex-1"
                          @blur="updateEnvString"
                        />
                        <t-button variant="text" theme="danger" shape="square" size="small" @click="removeEnvRow(idx)">
                          <template #icon><t-icon name="delete" /></template>
                        </t-button>
                      </div>
                      <t-button
                        dash
                        block
                        variant="outline"
                        size="small"
                        class="!rounded-lg text-xs"
                        @click="addEnvRow"
                      >
                        <template #icon><t-icon name="add" /></template>{{ $t('新增环境变量') }}
                      </t-button>
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('宿主机高级 Hosts 静态映射') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('让隔离容器连接宿主机底层接口，如配置') }}
                        <code class="font-mono text-xs">host.mslx.internal:host-gateway</code>。
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
                      <div
                        v-for="(item, idx) in hostList"
                        :key="idx"
                        class="flex items-center gap-1.5 bg-zinc-50 dark:bg-zinc-800/40 p-1.5 rounded-lg border border-zinc-200/50 dark:border-zinc-700/50"
                      >
                        <t-input
                          v-model="item.domain"
                          size="small"
                          :placeholder="$t('域名 (如 db.local)')"
                          class="!font-mono text-xs flex-1"
                          @blur="updateHostsString"
                        />
                        <span class="text-zinc-400 font-bold">-></span>
                        <t-input
                          v-model="item.ip"
                          size="small"
                          placeholder="IP"
                          class="!font-mono text-xs flex-1"
                          @blur="updateHostsString"
                        />
                        <t-button variant="text" theme="danger" shape="square" size="small" @click="removeHostRow(idx)">
                          <template #icon><t-icon name="delete" /></template>
                        </t-button>
                      </div>
                      <t-button
                        dash
                        block
                        variant="outline"
                        size="small"
                        class="!rounded-lg text-xs"
                        @click="addHostRow"
                      >
                        <template #icon><t-icon name="add" /></template>{{ $t('添加 Hosts 静态映射') }}
                      </t-button>
                    </div>
                  </div>

                  <div
                    class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
                  >
                    <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
                      <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
                        {{ $t('Docker CLI 原生附加参数 (ExtraArgs)') }}
                      </div>
                      <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                        {{ $t('直接透传给系统底层的') }}
                        <code class="font-mono text-xs">docker run</code> {{ $t('命令，非专业高级定制请留空。') }}
                      </div>
                    </div>
                    <div class="w-full md:w-[340px] shrink-0">
                      <t-input
                        v-model="formData.dockerExtraArgs"
                        :placeholder="$t('例如 --privileged 或 --dns=8.8.8.8')"
                        class="w-full !font-mono"
                      />
                    </div>
                  </div>
                </div>
              </t-collapse-panel>
            </t-collapse>
          </div>
        </template>

        <template v-if="showJavaOnly">
          <div
            class="flex items-center gap-2 mt-8 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
          >
            <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
            <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('核心管理') }}</h2>
          </div>

          <div
            class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
          >
            <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
              <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('服务端核心文件') }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                {{ $t('指定启动的 Jar 文件名。如果文件已存在于目录中，直接输入文件名即可。') }}
                <br />{{ $t('需要更新核心？点击下方“文件工具”') }}
              </div>
            </div>
            <div class="w-full md:w-[340px] shrink-0 flex flex-col">
              <t-input v-model="formData.core" :placeholder="$t('例如 server.jar')" class="w-full">
                <template #suffix>
                  <t-button
                    variant="text"
                    theme="primary"
                    size="small"
                    class="!rounded-md"
                    @click="showCoreTools = !showCoreTools"
                  >
                    {{ showCoreTools ? $t('收起工具') : $t('文件工具') }}
                  </t-button>
                </template>
              </t-input>

              <div
                v-if="showCoreTools"
                class="mt-3 p-3 bg-zinc-50 dark:bg-zinc-800/50 border border-zinc-200 dark:border-zinc-700 rounded-lg flex flex-col gap-3"
              >
                <t-alert
                  theme="info"
                  :message="$t('在此处操作会自动下载/上传文件，并填入上方的文件名。')"
                  class="!py-1.5 !px-3 !rounded-md text-xs"
                />
                <div class="flex gap-2">
                  <t-button
                    block
                    variant="outline"
                    class="!rounded-md bg-white dark:bg-zinc-900"
                    @click="showCoreSelector = true"
                  >
                    <template #icon><t-icon name="cloud-download" /></template>{{ $t('版本库') }}
                  </t-button>
                  <t-button
                    block
                    variant="outline"
                    class="!rounded-md bg-white dark:bg-zinc-900"
                    :loading="isUploading"
                    @click="triggerFileSelect"
                  >
                    <template #icon><t-icon name="upload" /></template>{{ $t('本地上传') }}
                  </t-button>
                </div>
                <input ref="uploadInputRef" type="file" accept=".jar" hidden @change="onFileChange" />
                <div v-if="isUploading" class="flex flex-col gap-1 mt-1 text-xs text-zinc-500">
                  <span>{{ $t('正在上传: {0}', [uploadedFileName]) }}</span>
                  <t-progress theme="line" :percentage="uploadProgress" />
                </div>
              </div>
            </div>
          </div>
        </template>

        <template v-if="showJavaOnly">
          <div
            class="flex items-center gap-2 mt-8 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
          >
            <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
            <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('资源限制') }}</h2>
          </div>

          <div
            class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
          >
            <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
              <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('内存分配') }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                {{ $t('设置 Java 堆内存大小 (Xms / Xmx)') }}
              </div>
            </div>

            <div class="w-full md:w-[340px] shrink-0 flex items-center gap-2">
              <div class="memory-input-group">
                <t-input-number
                  v-model="minMComputed"
                  :min="0"
                  :decimal-places="minUnit === 'GB' ? 1 : 0"
                  placeholder="Xms"
                  theme="normal"
                  class="input-left"
                />
                <t-select v-model="minUnit" :options="unitOptions" :clearable="false" class="select-right" />
              </div>
              <span class="text-zinc-400 mx-1 shrink-0">-</span>
              <div class="memory-input-group">
                <t-input-number
                  v-model="maxMComputed"
                  :min="0"
                  :decimal-places="maxUnit === 'GB' ? 1 : 0"
                  placeholder="Xmx"
                  theme="normal"
                  class="input-left"
                />
                <t-select v-model="maxUnit" :options="unitOptions" :clearable="false" class="select-right" />
              </div>
            </div>
          </div>
        </template>

        <div
          class="flex items-center gap-2 mt-8 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
        >
          <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
          <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('备份设置') }}</h2>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('备份策略') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('设置自动备份保留的最大数量，以及触发备份的延迟时间') }}
            </div>

            <div class="mt-2">
              <t-tooltip
                :content="$t('MSLX 向服务器发送 save-all 指令后，会等待指定的秒数，确保数据完全写入硬盘后再开始打包备份。')"
              >
                <span class="text-xs text-zinc-400 hover:text-zinc-500 cursor-help flex items-center gap-1 w-max">
                  <t-icon name="help-circle" /> {{ $t('什么是延迟时间？') }}
                </span>
              </t-tooltip>
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex items-center gap-3 p-[2px] -m-[2px]">
            <t-input-number
              v-model="formData.backupMaxCount"
              :min="1"
              :max="100"
              :placeholder="$t('保留份数')"
              theme="column"
              class="flex-1 min-w-0"
              :suffix="$t('份')"
            />
            <span class="text-zinc-400 shrink-0">/</span>
            <t-input-number
              v-model="formData.backupDelay"
              :min="0"
              :placeholder="$t('延迟时间')"
              theme="column"
              class="flex-1 min-w-0"
              :suffix="$t('秒')"
            />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('备份存放路径') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('选择备份文件存储的位置。推荐存储在实例文件夹外部以免误删。') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
            <t-select
              class="w-full"
              v-model="backupLocationType"
              :options="[
                { label: $t('实例文件夹内 (Instance)'), value: 'MSLX://Backup/Instance' },
                { label: $t('全局数据目录 (Data)'), value: 'MSLX://Backup/Data' },
                { label: $t('自定义绝对路径'), value: 'custom' },
              ]"
            />
            <t-input
              v-if="backupLocationType === 'custom'"
              v-model="customBackupPath"
              :placeholder="$t('输入备份存放的绝对路径')"
              class="w-full"
            />
          </div>
        </div>

        <template v-if="showJavaOnly">
          <div
            class="flex items-center gap-2 mt-8 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
          >
            <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
            <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('外置登录') }}</h2>
          </div>

          <div
            class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
          >
            <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
              <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">Yggdrasil API</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
                {{ $t('选择认证服务器。留空则表示使用官方正版登录 (或离线模式)。') }}
              </div>
            </div>
            <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
              <t-select v-model="authSelectType" :options="authOptions" class="w-full" />
              <t-input
                v-if="authSelectType === 'custom'"
                v-model="customAuthUrl"
                :placeholder="$t('输入 Authlib-Injector API 地址')"
                class="w-full"
              />
            </div>
          </div>
        </template>

        <div
          class="flex items-center gap-2 mt-8 mb-4 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
        >
          <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
          <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('高级设置') }}</h2>
        </div>
        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('RCON 通讯模式') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('指令发送模式。如果遇到无法在控制台输入指令，可以尝试启用 RCON。') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
            <t-select v-model="rconSelectType" :options="rconOptions" class="w-full" />
            <t-input
              v-if="rconSelectType === 'custom'"
              v-model="customRcon"
              :placeholder="$t('例如: 25575:password')"
              class="w-full"
            />
          </div>
        </div>

        <div
          v-if="formData.consoleSlashMode !== undefined"
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('控制台命令前缀') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('仅影响手动输入的命令。例如将 /help 发送为 help，保留 //wand。') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0">
            <t-select v-model="formData.consoleSlashMode" :options="consoleSlashOptions" class="w-full" />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('停止服务器指令') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('设置正常停止时所发送的指令，默认为stop') }}<br />{{ $t('设置为^c为发送Ctrl C (在部分环境可能无法发送成功)') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex items-center">
            <t-input v-model="formData.stopCommand" :placeholder="$t('请输入停止指令')" class="w-full" />
          </div>
        </div>


        <div
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('日志原彩显示') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('开启此选项后，将注入相关环境变量，以让MC终端日志输出原有的色彩样式') }}<br />{{ $t('此功能可以和日志染色功能搭配使用') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-switch v-model="formData.allowOriginASCIIColors" size="large" />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('仿真终端模式 (测试)') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('开启后，实例将通过操作系统伪终端（ConPTY / POSIX PTY）启动，原生支持 Tab 命令自动补全、Ctrl+C 中断与全功能控制台交互。') }}<br />{{ $t('保存后重启实例生效。本功能为测试功能，如遇到问题，请在 Github Issues 反馈 ～') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-switch v-model="formData.enablePty" size="large" />
          </div>
        </div>


        <div
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('玩家监控') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('开启此选项后，MSLX将自动为您监控在线的玩家列表') }}<br />{{ $t('以及使用可视化黑白名单/管理员等功能') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-switch v-model="formData.monitorPlayers" size="large" />
          </div>
        </div>


        <div
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('自动重启') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('当服务器崩溃或意外停止时尝试自动重启') }}<br />{{ $t('熔断机制: 若5分钟内尝试重启次数达到 5 次，则停止尝试重启') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-switch v-model="formData.autoRestart" size="large" />
          </div>
        </div>

        <div
          v-if="formData.autoRestart"
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('强制自动重启') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('开启此功能后，就算服务器是正常退出的也会强制重启(正常退出 => 退出代码 0)') }}<br />{{ $t('不影响手动在面板关闭服务器') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-switch v-model="formData.forceAutoRestart" size="large" />
          </div>
        </div>


        <div
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('关服强制结束时间') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('设置在发出Stop指令或关服请求后，等待多久后强制结束进程') }}<br />{{ $t('可设置10 - 300 s') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-input-number v-model="formData.forceExitDelay" class="w-full" />
          </div>
        </div>


        <div
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('忽略EULA提示') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('若您的实例并非MC服务器，可打开此选项') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-switch v-model="formData.ignoreEula" size="large" />
          </div>
        </div>


        <div
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('随守护进程启动') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('当物理机开机/面板启动时，自动启动此实例') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-switch v-model="formData.runOnStartup" size="large" />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('实例到期时间') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('设定该服务端实例的软件租约截止线。到期后，系统将自动关停该实例，且拒绝再次启动。留空代表永不过期。') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex items-center">
            <t-date-picker
              v-model="formData.expireTime"
              enable-time-picker
              allow-input
              clearable
              :placeholder="$t('请选择到期时间（留空为无限期）')"
              value-type="YYYY-MM-DD HH:mm:ss"
              class="w-full"
            />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('联动 FRP 隧道自启停') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('开启绑定后，当前 MC 服务器在') }}<b>{{ $t('启动成功时') }}</b>{{ $t('会自动唤醒对应的 Frpc 隧道，在') }}<b>{{ $t('服务器关闭/意外崩溃时') }}</b>{{ $t('会自动停止该隧道。') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex flex-col gap-2">
            <t-radio-group v-model="frpInputType" variant="default-filled" size="small" class="w-full mb-1">
              <t-radio-button value="select">{{ $t('从隧道列表多选') }}</t-radio-button>
              <t-radio-button value="manual">{{ $t('手动输入(8位ID)') }}</t-radio-button>
            </t-radio-group>

            <!-- 列表多选 -->
            <t-select
              v-if="frpInputType === 'select'"
              v-model="bindFrpIdArray"
              multiple
              clearable
              :placeholder="$t('请多选需要联动挂载的 FRP 隧道')"
              :options="frpOptions"
              class="w-full"
            />

            <!-- 手动输入 -->
            <t-input
              v-else
              v-model="formData.bindFrpId"
              :placeholder="$t('格式如: 10000001,10000002')"
              class="w-full !font-mono"
            />
            <div class="text-[11px] text-zinc-400">
              {{ $t('当前绑定值:') }} <span class="font-mono text-[var(--color-primary)]">{{ formData.bindFrpId || $t('无') }}</span>
            </div>
          </div>
        </div>

        <div
          v-if="showJavaOnly"
          class="flex flex-col md:flex-row md:items-center justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('强制Java使用UTF8') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('此功能可以解决部分游戏内中文乱码的问题（特别是Windows系统上）') }}<br />{{ $t('开启此功能后请务必将下面的') }}<b>{{ $t('文件编码') }}</b>{{ $t('设置设置为') }}<b
                >UTF-8</b
              >
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex md:justify-end items-center">
            <t-switch v-model="formData.forceJvmUTF8" size="large" />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('控制台编码') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('设置输入输出流的字符集，乱码时请尝试切换') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex items-center gap-3 p-[2px] -m-[2px]">
            <t-select v-model="formData.inputEncoding" :options="encodingOptions" :label="$t('输入')" class="flex-1 min-w-0" />
            <t-select
              v-model="formData.outputEncoding"
              :options="encodingOptions"
              :label="$t('输出')"
              class="flex-1 min-w-0"
            />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('文件编码') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('设置文件编辑和保存时的编码格式，乱码时请尝试切换。(一般Windows是GBK，其他是UTF-8。)') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex">
            <t-select v-model="formData.fileEncoding" :options="fileEncodingOptions" class="w-full" />
          </div>
        </div>

        <div class="border-b mt-8 border-dashed border-zinc-200/60 dark:border-zinc-700/60">
          <div class="flex items-center gap-2">
            <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
            <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('路径设置') }}</h2>
          </div>
          <div class="text-xs text-[var(--td-text-color-secondary)] font-mono mt-1 pl-3 pt-1 pb-1">
            {{ $t('这里一般不需要改动，除非服务端路径不是根目录（如MCDR）。') }}
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">
              {{ $t('Server.properties 路径') }}
            </div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('相对实例路径，用于读取端口、难度、游戏模式等服务端配置') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex">
            <t-input
              v-model="formData.serverPropertiesPath"
              :placeholder="$t('server.properties 或 config/server.properties')"
              class="w-full"
            />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('插件目录路径') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('相对实例路径，用于读取和管理服务端插件文件') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex">
            <t-input v-model="formData.pluginsPath" :placeholder="$t('plugins 或 custom/plugins')" class="w-full" />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('模组目录路径') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('相对实例路径，用于读取和管理服务端模组文件') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex">
            <t-input v-model="formData.modsPath" :placeholder="$t('mods 或 custom/mods')" class="w-full" />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('地图目录路径') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('相对实例路径，用于世界渲染图读取 level.dat 和 region 地图文件') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex">
            <t-input v-model="formData.worldPath" :placeholder="$t('world 或 saves/world')" class="w-full" />
          </div>
        </div>

        <div
          class="flex flex-col md:flex-row md:items-start justify-between p-3 md:p-4 border-b border-dashed border-zinc-100 dark:border-zinc-800/60 hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20 transition-colors rounded-xl"
        >
          <div class="flex-1 pr-0 md:pr-8 mb-3 md:mb-0 min-w-[200px]">
            <div class="text-sm font-medium text-[var(--td-text-color-primary)] leading-snug">{{ $t('Region 目录路径') }}</div>
            <div class="text-xs text-[var(--td-text-color-secondary)] mt-1 leading-relaxed">
              {{ $t('相对地图目录路径，用于世界渲染图读取 r.x.z.mca 文件。默认 region；下界可填 DIM-1/region，末地可填 DIM1/region') }}
            </div>
          </div>
          <div class="w-full md:w-[340px] shrink-0 flex">
            <t-input v-model="formData.regionPath" :placeholder="$t('region 或 DIM-1/region')" class="w-full" />
          </div>
        </div>

        <div
          v-if="userStore.isAdmin"
          class="sticky bottom-1 z-50 ml-auto w-max flex items-center gap-2 p-1.5 mt-2 mb-2 border border-zinc-200/80 dark:border-zinc-800 bg-white dark:bg-zinc-900 shadow-xl shadow-black/10 dark:shadow-black/40 rounded-full transition-all"
        >
          <t-button
            theme="default"
            variant="text"
            class="!rounded-full !px-5 text-zinc-500 hover:text-zinc-700 dark:hover:text-zinc-300"
            @click="initData"
          >
            {{ $t('重置更改') }}
          </t-button>

          <t-button
            theme="primary"
            type="submit"
            class="!rounded-full !px-6 shadow-md shadow-[var(--color-primary)]/30"
            :loading="submitting"
            :disabled="!loaded"
          >
            {{ $t('保存设置') }}
          </t-button>
        </div>
      </t-form>
    </t-loading>

    <server-core-selector v-model:visible="showCoreSelector" @confirm="onCoreSelected" />

    <t-dialog
      v-model:visible="showProgressDialog"
      :header="$t('正在应用更新')"
      :footer="false"
      :close-on-overlay-click="false"
      :close-btn="false"
      width="600px"
      attach="body"
    >
      <div class="flex flex-col gap-4 pt-2">
        <t-progress theme="plump" :percentage="progressPercent" :label="`${progressPercent}%`" />
        <div
          class="h-48 bg-zinc-950 rounded-xl p-3 overflow-y-auto font-mono text-xs text-zinc-300 shadow-inner border border-zinc-800"
        >
          <div v-for="(log, idx) in progressLogs" :key="idx" class="mb-1 leading-relaxed">
            <span class="text-zinc-600 mr-2 select-none">{{ log.time }}</span> {{ log.msg }}
          </div>
        </div>
        <div v-if="progressPercent === 100" class="text-right mt-2">
          <t-button theme="primary" class="!rounded-lg" @click="showProgressDialog = false">{{ $t('关闭并刷新') }}</t-button>
        </div>
      </div>
    </t-dialog>
  </div>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";

/* === 内存输入框 === */
.memory-input-group {
  display: flex;
  align-items: center;
  max-width: 110px;
  width: 100%;

  /* 左边的数字输入框 */
  .input-left {
    flex: 1;
    min-width: 0;

    &.t-input-number {
      border-top-right-radius: 0 !important;
      border-bottom-right-radius: 0 !important;
      border-right: none !important;
    }

    :deep(.t-input) {
      border-top-right-radius: 0 !important;
      border-bottom-right-radius: 0 !important;
      border-right: none !important;
      padding: 0 !important;
    }

    /* 数字绝对居中 */
    :deep(.t-input__inner) {
      text-align: center !important;
    }
  }

  /* 右边的单位选择器 */
  .select-right {
    width: 40px !important;
    flex-shrink: 0;

    :deep(.t-input) {
      border-top-left-radius: 0 !important;
      border-bottom-left-radius: 0 !important;
      background-color: var(--td-bg-color-secondarycontainer) !important;
      padding: 0 !important;
    }

    :deep(.t-input__inner) {
      text-align: center !important;
      padding: 0 !important;
      font-size: 12px !important;
      color: var(--td-text-color-secondary) !important;
    }

    /* 隐藏下拉箭头 */
    :deep(.t-select__right-icon) {
      display: none !important;
    }
  }
}

:deep(.t-input-number.w-full) {
  width: 100% !important;

  .t-input__wrap {
    width: 100% !important;
    flex: 1 1 auto !important;
  }

  .t-input {
    width: 100% !important;
  }
}
</style>
