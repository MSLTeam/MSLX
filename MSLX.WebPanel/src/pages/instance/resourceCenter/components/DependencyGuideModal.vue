<script lang="ts" setup>
import { locale, t } from '@/i18n';
import { ref, reactive, watch, computed, onUnmounted } from 'vue';
import { useRouter } from 'vue-router';
import { getResourceDetail, getResourceVersions, type ResourceVersionModel, type ResourceModel, type ResourceDependencyModel } from '@/api/resourceCenter';
import { MessagePlugin } from 'tdesign-vue-next';
import { useTaskStore } from '@/store';
import { addOfflineDownloadTask, getOfflineDownloadTaskStatus, getPluginsOrModsList } from '@/api/files';

const props = defineProps<{
  visible: boolean;
  version: ResourceVersionModel | null;
  mainResource: ResourceModel | null;
  instanceId?: number | null;
  resourceType?: number; // 0=Mod, 1=资源包, 2=数据包, 3=光影, 4=整合包, 5=插件
  gameVersion?: string;
  loader?: string;
}>();

const emit = defineEmits(['update:visible', 'download-complete']);

const dialogVisible = computed({
  get: () => props.visible,
  set: (val) => emit('update:visible', val)
});

const loading = ref(false);
const resolvedDependencies = ref<any[]>([]);
const installedFiles = ref<string[]>([]);
const resolvedTargetFolder = ref('');
const targetFolderError = ref('');
let loadSequence = 0;
const router = useRouter();

const downloadMode = ref<'browser' | 'instance'>('browser');
const isSupportInstance = computed(() => {
  if (props.resourceType === 4) {
    if (props.mainResource?.provider === 1 && props.version?.environment !== 1) {
      return false;
    }
    return true;
  }
  return props.resourceType === 0 || props.resourceType === 5;
});

const isInstanceRadioDisabled = computed(() => {
  if (props.resourceType === 4) return !isSupportInstance.value;
  return !props.instanceId || !isSupportInstance.value;
});

const instanceRadioLabel = computed(() => {
  if (props.resourceType === 4) {
    if (props.mainResource?.provider === 1 && props.version?.environment !== 1) {
      return t('仅支持CF服务端包部署');
    }
    return t('部署为新实例');
  }
  return isSupportInstance.value ? t('直装到服务端实例') : t('该类型不支持直装');
});

watch([() => props.instanceId, () => props.resourceType, () => props.visible, isSupportInstance], () => {
  if (props.visible) {
    if (props.resourceType === 4) {
      downloadMode.value = isSupportInstance.value ? 'instance' : 'browser';
    } else if (props.instanceId && isSupportInstance.value) {
      downloadMode.value = 'instance';
    } else {
      downloadMode.value = 'browser';
    }
  }
}, { immediate: true });

const resourceLabel = computed(() => {
  switch (props.resourceType) {
    case 0: return t('主模组');
    case 1: return t('材质包');
    case 2: return t('数据包');
    case 3: return t('光影包');
    case 4: return t('整合包');
    case 5: return t('主插件');
    default: return t('目标资源');
  }
});

const checkInstalled = (name: string, filename?: string) => {
  if (!installedFiles.value.length) return false;
  if (filename && installedFiles.value.includes(filename.toLowerCase())) return true;
  const slug = name.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
  if (slug.length > 2 && installedFiles.value.some(f => f.includes(slug))) return true;
  const cleanToken = slug.replace(/-(forge|fabric|neoforge|api)$/, '');
  if (cleanToken.length > 3 && installedFiles.value.some(f => f.includes(cleanToken))) return true;
  return false;
};

const activeGameVersion = computed(() => props.gameVersion || props.version?.gameVersions?.[0] || '');
const activeLoader = computed(() => props.loader || props.version?.loaders?.[0] || '');
const resolvingSubDeps = ref(false);

const loadDependencies = async () => {
  const sequence = ++loadSequence;
  const version = props.version;
  loading.value = true;
  resolvingSubDeps.value = false;
  resolvedDependencies.value = [];
  installedFiles.value = [];
  resolvedTargetFolder.value = '';
  targetFolderError.value = '';

  if (props.instanceId && (props.resourceType === 0 || props.resourceType === 5)) {
    try {
      const targetFolder = props.resourceType === 5 ? 'plugins' : 'mods';
      const res = await getPluginsOrModsList(props.instanceId, targetFolder, false);
      if (sequence !== loadSequence) return;
      if (!res.path) throw new Error(t('无法获取配置目录，请升级目标节点的 Daemon 后重试'));
      resolvedTargetFolder.value = res.path;
      if (res && res.jarFiles) {
        installedFiles.value = res.jarFiles.map(f => f.toLowerCase());
      }
    } catch (e: any) {
      if (sequence !== loadSequence) return;
      targetFolderError.value = e.message || t('获取配置目录失败，请重新打开弹窗重试');
    }
  }

  if (!version?.dependencies?.length) {
    loading.value = false;
    return;
  }

  const visitedRequired = new Set<string>();
  const optionalDepsToProcess: ResourceDependencyModel[] = [];
  const resolvedMap = new Map<string, any>();
  const gameVersion = activeGameVersion.value;
  const loader = activeLoader.value;

  // 第一阶段：仅沿必需依赖（type === 0）向下递归解析
  const resolveRequiredRecursive = async (deps: ResourceDependencyModel[]) => {
    for (const dep of deps) {
      if (dep.type === 0) {
        if (visitedRequired.has(dep.projectId)) continue;
        visitedRequired.add(dep.projectId);

        try {
          const detail = await getResourceDetail(dep.provider, dep.projectId);
          if (detail) {
            const versions = await getResourceVersions(dep.provider, dep.projectId, gameVersion, loader);
            const selected = versions && versions.length > 0 ? versions[0] : null;
            const isInstalled = checkInstalled(detail.name, selected?.filename);

            resolvedMap.set(dep.projectId, {
              ...dep,
              type: 0, // 确保为必需
              name: detail.name,
              iconUrl: detail.iconUrl,
              summary: detail.summary,
              selectedVersion: selected,
              candidateVersions: versions || [],
              alreadyInstalled: isInstalled,
              selected: !isInstalled
            });

            if (selected && selected.dependencies && selected.dependencies.length > 0) {
              // 收集子依赖中的可选依赖
              for (const childDep of selected.dependencies) {
                if (childDep.type === 1) {
                  optionalDepsToProcess.push(childDep);
                }
              }
              // 仅继续递归必需子依赖
              await resolveRequiredRecursive(selected.dependencies);
            }
          }
        } catch (e) {
          console.error('Failed to load required dependency', dep.projectId, e);
        }
      } else if (dep.type === 1) {
        optionalDepsToProcess.push(dep);
      }
    }
  };

  // 第二阶段：浅层解析可选依赖（不递归可选依赖的子依赖）
  const resolveOptionalDependencies = async () => {
    const visitedOptional = new Set<string>();
    for (const dep of optionalDepsToProcess) {
      if (resolvedMap.has(dep.projectId) && resolvedMap.get(dep.projectId).type === 0) {
        continue; // 已作为必需依赖收录，无需重复处理
      }
      if (visitedOptional.has(dep.projectId)) continue;
      visitedOptional.add(dep.projectId);

      try {
        const detail = await getResourceDetail(dep.provider, dep.projectId);
        if (detail) {
          const versions = await getResourceVersions(dep.provider, dep.projectId, gameVersion, loader);
          const selected = versions && versions.length > 0 ? versions[0] : null;
          const isInstalled = checkInstalled(detail.name, selected?.filename);

          if (!resolvedMap.has(dep.projectId) || resolvedMap.get(dep.projectId).type !== 0) {
            resolvedMap.set(dep.projectId, {
              ...dep,
              type: 1, // 可选
              name: detail.name,
              iconUrl: detail.iconUrl,
              summary: detail.summary,
              selectedVersion: selected,
              candidateVersions: versions || [],
              alreadyInstalled: isInstalled,
              selected: false // 可选依赖默认不勾选
            });
          }
        }
      } catch (e) {
        console.error('Failed to load optional dependency', dep.projectId, e);
      }
    }
  };

  await resolveRequiredRecursive(version.dependencies);
  await resolveOptionalDependencies();

  if (sequence !== loadSequence) return;
  resolvedDependencies.value = Array.from(resolvedMap.values()).sort((a, b) => {
    if (a.type !== b.type) return a.type - b.type;
    if (a.alreadyInstalled !== b.alreadyInstalled) return a.alreadyInstalled ? 1 : -1;
    return a.name.localeCompare(b.name, locale);
  });
  loading.value = false;
};

const handleDependencyCheck = async (dep: any, checked: boolean) => {
  const sequence = loadSequence;
  dep.selected = checked;
  if (dep.type !== 1) return;

  if (checked) {
    let selected = dep.selectedVersion;
    if (!selected && dep.candidateVersions?.length > 0) {
      selected = dep.candidateVersions[0];
    }
    if (!selected) {
      try {
        const versions = await getResourceVersions(dep.provider, dep.projectId, activeGameVersion.value, activeLoader.value);
        if (sequence !== loadSequence) return;
        if (versions && versions.length > 0) {
          selected = versions[0];
          dep.selectedVersion = selected;
        }
      } catch { /* empty */ }
    }

    if (!selected?.dependencies || selected.dependencies.length === 0) {
      return;
    }

    dep.loadingSubDeps = true;
    resolvingSubDeps.value = true;
    try {
      await resolveSubDependencies(dep, selected.dependencies);
    } catch (e) {
      console.error('Failed to resolve sub-dependencies for', dep.name, e);
    } finally {
      dep.loadingSubDeps = false;
      if (sequence === loadSequence) resolvingSubDeps.value = false;
    }
  } else {
    removeSubDependencies(dep.projectId);
  }
};

const resolveSubDependencies = async (parentDep: any, deps: ResourceDependencyModel[]) => {
  const sequence = loadSequence;
  const gv = activeGameVersion.value;
  const ld = activeLoader.value;
  const visited = new Set<string>([parentDep.projectId]);

  const recurse = async (subDeps: ResourceDependencyModel[]) => {
    for (const dep of subDeps) {
      if (sequence !== loadSequence) return;
      if (dep.type !== 0) continue;
      if (visited.has(dep.projectId)) continue;
      visited.add(dep.projectId);

      const existing = resolvedDependencies.value.find(d => d.projectId === dep.projectId);
      if (existing) {
        if (!existing.alreadyInstalled) {
          existing.selected = true;
        }
        if (existing.introducedBy && !existing.introducedBy.includes(parentDep.projectId)) {
          existing.introducedBy.push(parentDep.projectId);
        }
        continue;
      }

      try {
        const detail = await getResourceDetail(dep.provider, dep.projectId);
        if (detail) {
          const versions = await getResourceVersions(dep.provider, dep.projectId, gv, ld);
          if (sequence !== loadSequence) return;
          const selected = versions && versions.length > 0 ? versions[0] : null;
          const isInstalled = checkInstalled(detail.name, selected?.filename);

          resolvedDependencies.value.push({
            ...dep,
            type: 0,
            name: detail.name,
            iconUrl: detail.iconUrl,
            summary: detail.summary,
            selectedVersion: selected,
            candidateVersions: versions || [],
            alreadyInstalled: isInstalled,
            selected: !isInstalled,
            introducedBy: [parentDep.projectId]
          });

          if (selected?.dependencies?.length) {
            await recurse(selected.dependencies);
          }
        }
      } catch (e) {
        console.error('Failed to load sub-dependency', dep.projectId, e);
      }
    }
  };

  await recurse(deps);

  if (sequence !== loadSequence) return;
  resolvedDependencies.value.sort((a, b) => {
    if (a.type !== b.type) return a.type - b.type;
    if (a.alreadyInstalled !== b.alreadyInstalled) return a.alreadyInstalled ? 1 : -1;
    return a.name.localeCompare(b.name, locale);
  });
};

const removeSubDependencies = (parentProjectId: string) => {
  const toRemoveIds = new Set<string>();

  const collectRemovals = (pId: string) => {
    for (const d of resolvedDependencies.value) {
      if (d.introducedBy && d.introducedBy.includes(pId)) {
        d.introducedBy = d.introducedBy.filter((id: string) => id !== pId);
        if (d.introducedBy.length === 0) {
          toRemoveIds.add(d.projectId);
          collectRemovals(d.projectId);
        }
      }
    }
  };

  collectRemovals(parentProjectId);

  if (toRemoveIds.size > 0) {
    resolvedDependencies.value = resolvedDependencies.value.filter(d => !toRemoveIds.has(d.projectId));
  }
};

// 离线下载状态
interface DownloadTaskState {
  id: string;
  name: string;
  taskId?: string;
  progress: number;
  message: string;
  status: 'pending' | 'processing' | 'completed' | 'failed';
}
const downloadingState = ref(false);
const downloadTasks = ref<DownloadTaskState[]>([]);
let pollingTimer: ReturnType<typeof setInterval> | null = null;

const cleanupPolling = () => {
  if (pollingTimer) {
    clearInterval(pollingTimer);
    pollingTimer = null;
  }
};

onUnmounted(() => cleanupPolling());

watch([() => props.visible, () => props.instanceId, () => props.resourceType, () => props.version], () => {
  ++loadSequence;
  resolvedTargetFolder.value = '';
  if (props.visible) {
    downloadingState.value = false;
    downloadTasks.value = [];
    cleanupPolling();
    loadDependencies();
  }
}, { immediate: true });

const singleDownload = async (url: string, filename: string) => {
  if (downloadMode.value === 'instance' && props.instanceId && isSupportInstance.value && props.resourceType !== 4) {
    try {
      if (loading.value || !resolvedTargetFolder.value) return;
      const targetFolder = resolvedTargetFolder.value;
      await addOfflineDownloadTask(props.instanceId, targetFolder, url, filename);
      MessagePlugin.success(t('已向实例发送下载任务: {0}', [filename]));
    } catch (e) {
      MessagePlugin.error(t('下载任务发送失败: {0}', [e.message]));
    }
  } else {
    window.open(url, '_blank');
  }
};

const handleDownloadAll = async () => {
  if (downloadMode.value === 'browser') {
    // 浏览器批量下载
    if (props.version) {
      window.open(props.version.downloadUrl, '_blank');
    }
    for (const dep of resolvedDependencies.value) {
      if (dep.selected && dep.selectedVersion && !dep.alreadyInstalled) {
        window.open(dep.selectedVersion.downloadUrl, '_blank');
      }
    }
    emit('download-complete');
    dialogVisible.value = false;
    return;
  }

  // 部署为新实例模式
  if (downloadMode.value === 'instance' && props.resourceType === 4 && isSupportInstance.value) {
    const format = props.mainResource?.provider === 0 ? 'mrpack' : 'zip';
    router.push({
      path: '/instance/create',
      query: {
        mode: 2,
        packageUrl: props.version?.downloadUrl,
        packageName: props.mainResource?.name,
        packageFormat: format,
        gameVersion: props.version?.gameVersions?.[0],
        loader: props.version?.loaders?.[0],
      }
    });
    dialogVisible.value = false;
    return;
  }

  // 服务端直装模式，进入进度展示
  if (!props.instanceId || !isSupportInstance.value || loading.value || !resolvedTargetFolder.value) return;
  const instanceId = props.instanceId;
  downloadingState.value = true;
  downloadTasks.value = [];

  const targetFolder = resolvedTargetFolder.value;

  const addQueueItem = (name: string, url: string, filename: string) => {
    const state = reactive<DownloadTaskState>({ id: url, name, progress: 0, message: t('准备中...'), status: 'pending' });
    downloadTasks.value.push(state);

    addOfflineDownloadTask(instanceId, targetFolder, url, filename).then((res: any) => {
      const tid = res?.taskId;
      if (tid && typeof tid === 'string') {
        state.taskId = tid;
        state.message = t('排队中...');
      } else {
        state.status = 'failed';
        state.message = t('无法获取任务ID');
      }
    }).catch((e) => {
      state.status = 'failed';
      state.message = t('发送任务失败: {0}', [e.message]);
    });
  };

  if (props.version) {
    addQueueItem(props.mainResource?.name || resourceLabel.value, props.version.downloadUrl, props.version.filename);
  }
  for (const dep of resolvedDependencies.value) {
    if (dep.selected && dep.selectedVersion && !dep.alreadyInstalled) {
      addQueueItem(dep.name, dep.selectedVersion.downloadUrl, dep.selectedVersion.filename);
    }
  }

  setTimeout(() => {
    useTaskStore().fetchTasks();
    useTaskStore().startPolling();
  }, 500);

  // 启动轮询
  cleanupPolling();
  pollingTimer = setInterval(async () => {
    let allDone = true;
    for (const task of downloadTasks.value) {
      if (task.status === 'completed' || task.status === 'failed') continue;
      allDone = false;
      if (task.taskId) {
        try {
          const res: any = await getOfflineDownloadTaskStatus(task.taskId);
          // 解析后端返回的 progress 和 message
          const statusData = res?.data || res;
          if (statusData) {
            task.progress = statusData.progress || 0;
            task.message = statusData.message || '';
            task.status = statusData.status || 'processing';

            // 后端返回状态为 error 等同于 failed
            if (task.status === 'error' as any) task.status = 'failed';
            if (task.status === 'success' as any) task.status = 'completed';
          }
        } catch { /* empty */ }
      }
    }
    if (allDone) {
      cleanupPolling();
    }
  }, 1000);
};
</script>

<template>
  <t-dialog v-model:visible="dialogVisible" :header="downloadingState ? $t('下载进度') : $t('下载确认与前置依赖')" width="600px" :footer="false">

    <!-- 进度视图 -->
    <div v-if="downloadingState" class="flex flex-col gap-3 pb-4">
      <div v-for="task in downloadTasks" :key="task.id" class="p-3 bg-[var(--td-bg-color-secondarycontainer)] rounded-lg">
        <div class="flex justify-between text-sm font-bold mb-2">
          <span>{{ task.name }}</span>
          <span :class="{
            'text-[var(--td-success-color)]': task.status === 'completed',
            'text-[var(--td-error-color)]': task.status === 'failed',
            'text-[var(--td-text-color-secondary)]': task.status === 'pending',
            'text-[var(--td-brand-color)]': task.status === 'processing'
          }">{{ task.status === 'completed' ? $t('已完成') : task.status === 'failed' ? $t('下载失败') : (task.progress + '%') }}</span>
        </div>
        <t-progress theme="plump" :percentage="task.progress" :color="task.status === 'failed' ? 'var(--td-error-color)' : undefined" />
        <div class="text-xs text-[var(--td-text-color-secondary)] mt-2">{{ task.message }}</div>
      </div>

      <div class="flex justify-end gap-2 mt-4 pt-4 border-t border-[var(--td-component-border)]">
        <t-button v-if="downloadTasks.every(t => t.status === 'completed' || t.status === 'failed')" theme="primary" @click="dialogVisible = false; emit('download-complete')">{{ $t('完成并关闭') }}</t-button>
        <t-button v-else theme="default" @click="dialogVisible = false">{{ $t('后台下载') }}</t-button>
      </div>
    </div>

    <!-- 确认视图 -->
    <div v-else class="flex flex-col gap-4 pb-4">
      <div v-if="loading" class="flex justify-center p-8">
        <t-loading :text="$t('正在解析前置依赖...')" />
      </div>

      <template v-else>
        <!-- 下载模式选择 -->
        <div class="flex items-center justify-between p-3 bg-[var(--td-bg-color-container)] border border-[var(--td-component-border)] rounded-lg">
          <span class="font-bold text-[var(--td-text-color-primary)]">{{ $t('下载方式') }}</span>
          <t-radio-group v-model="downloadMode" variant="default-filled">
            <t-radio-button value="browser">{{ $t('本地浏览器下载') }}</t-radio-button>
            <t-radio-button value="instance" :disabled="isInstanceRadioDisabled">
              {{ instanceRadioLabel }}
            </t-radio-button>
          </t-radio-group>
        </div>

        <t-alert v-if="targetFolderError" theme="error" :message="targetFolderError" />

        <!-- 主模组 -->
        <div class="p-3 bg-[var(--td-bg-color-container)] border border-[var(--td-component-border)] rounded-lg">
          <div class="font-bold text-[var(--td-text-color-primary)]">{{ resourceLabel }}: {{ mainResource?.name }}</div>
          <div class="text-sm text-[var(--td-text-color-secondary)]">{{ version?.name }}</div>
        </div>

        <!-- 前置依赖列表 -->
        <div v-if="resolvedDependencies.length > 0">
          <div class="font-bold mb-2">{{ $t('包含前置依赖:') }}</div>
          <div class="flex flex-col gap-2 max-h-60 overflow-y-auto custom-scrollbar">
            <div v-for="dep in resolvedDependencies" :key="dep.projectId"
                 class="flex items-center justify-between p-2 border border-[var(--td-component-border)] rounded-lg bg-[var(--td-bg-color-secondarycontainer)]">
              <div class="flex items-center gap-3 min-w-0">
                <t-checkbox
                  v-model="dep.selected"
                  :disabled="dep.alreadyInstalled || dep.loadingSubDeps"
                  @change="(val: boolean) => handleDependencyCheck(dep, val)"
                />
                <t-avatar :image="dep.iconUrl" size="32px" shape="round">
                  <template #icon>{{ dep.name?.charAt(0) || '?' }}</template>
                </t-avatar>
                <div class="min-w-0">
                  <div class="text-sm font-bold flex items-center gap-2">
                    {{ dep.name }}
                    <t-tag v-if="dep.type === 0" theme="danger" size="small" variant="light">{{ $t('必需') }}</t-tag>
                    <t-tag v-else theme="primary" size="small" variant="light">{{ $t('可选') }}</t-tag>
                    <t-tag v-if="dep.alreadyInstalled" theme="success" size="small" variant="light">{{ $t('已安装') }}</t-tag>
                    <t-loading v-if="dep.loadingSubDeps" size="small" :text="$t('正在扫描子依赖...')" class="text-xs text-[var(--td-brand-color)]" />
                  </div>
                  <div class="text-xs text-[var(--td-text-color-secondary)] truncate">
                    {{ dep.selectedVersion?.name || $t('未找到兼容版本') }}
                  </div>
                </div>
              </div>
              <t-button v-if="dep.selectedVersion && !dep.alreadyInstalled" size="small" theme="default" :disabled="downloadMode === 'instance' && (loading || !resolvedTargetFolder)" @click="singleDownload(dep.selectedVersion.downloadUrl, dep.selectedVersion.filename)">{{ $t('单下') }}</t-button>
            </div>
          </div>
        </div>

        <div class="flex justify-between items-center mt-4 pt-4 border-t border-[var(--td-component-border)]">
          <div class="text-sm text-[var(--td-text-color-secondary)]">
            <span v-if="downloadMode === 'instance' && props.resourceType !== 4 && !props.instanceId && isSupportInstance" class="text-[var(--td-error-color)]">{{ $t('请先在页面右上角选择目标实例') }}</span>
          </div>
          <div class="flex gap-2">
            <t-button theme="default" @click="dialogVisible = false">{{ $t('取消') }}</t-button>
            <t-button
              theme="primary"
              :loading="loading || resolvingSubDeps"
              :disabled="loading || resolvingSubDeps || (downloadMode === 'instance' && props.resourceType !== 4 && !resolvedTargetFolder)"
              @click="handleDownloadAll"
            >
              {{ $t('{0} ({1}个文件)', [downloadMode === 'browser' ? $t('下载') : (props.resourceType === 4 ? $t('部署') : $t('直装')), (resolvedDependencies.filter(d => d.selected && d.selectedVersion && !d.alreadyInstalled).length) + 1]) }}
            </t-button>
          </div>
        </div>
      </template>
    </div>
  </t-dialog>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";
.custom-scrollbar {
  &::-webkit-scrollbar {
    width: 6px;
  }
  &::-webkit-scrollbar-thumb {
    @apply bg-zinc-300 dark:bg-zinc-600 rounded-full;
  }
}
</style>
