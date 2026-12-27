<script setup lang="ts">
import { t } from '@/i18n';
import { getPageNodeId } from '@/utils/nodeTarget';
const targetNodeId = getPageNodeId();
import { getDaemonStatusInfo } from '@/api/update';
import { onUnmounted as cleanupPluginPage } from 'vue';
import { confirmNodeAction } from '@/utils/nodeDialog';
import { computed, onMounted, onUnmounted, reactive, ref } from 'vue';
import {
  UserIcon,
  LinkIcon,
  HomeIcon,
  ExtensionIcon,
  StoreIcon,
  DeleteIcon,
  RocketFilledIcon,
  UploadIcon,
} from 'tdesign-icons-vue-next';
import { DialogPlugin, MessagePlugin } from 'tdesign-vue-next';

import Result from '@/components/result/index.vue';
import { useUserStore, useNodeStore } from '@/store';
import { PluginMultiNodeSupport, pluginStatusLabel } from '@/api/model/plugins';
import type { PluginListModel } from '@/api/model/plugins';
import {
  getPluginList,
  postPluginAction,
  postInstallPlugin,
  getInstallPluginStatus,
  getPluginUpdates,
} from '@/api/plugins';
import type { MarketPluginVersionModel } from '@/api/model/plugins';
import NotificationPlugin from 'tdesign-vue-next/es/notification/plugin';
import { DownloadIcon } from 'tdesign-icons-vue-next';

const userStore = useUserStore();
const nodeStore = useNodeStore();
const hasSlaveNodes = computed(() => targetNodeId !== 'local' || nodeStore.hasSlaveNodes);
const targetSystemVersion = ref(targetNodeId === 'local' ? userStore.userInfo.version : '');
onMounted(async () => {
  try { targetSystemVersion.value = (await getDaemonStatusInfo(targetNodeId)).version || ''; }
  catch { /* The target validates SDK compatibility again before installation. */ }
});
const loading = ref(true);
const actionLoading = ref(false);
const isError = ref(false);
const plugins = ref<PluginListModel[]>([]);

const availableUpdates = ref<Record<string, MarketPluginVersionModel & { appId: string }>>({});
const updateState = reactive({ isUpdating: false, targetId: '', progress: 0, message: '', timer: null as any });

const emit = defineEmits(['go-market', 'upload-plugin']);

async function getList() {
  try {
    loading.value = true;
    isError.value = false;
    const res = await getPluginList(undefined, targetNodeId);
    plugins.value = res;
    if (plugins.value.length > 0) {
      checkUpdates(plugins.value.map((p) => p.id));
    }
  } catch (error: any) {
    console.error(error);
    isError.value = true;
    MessagePlugin.error(t('获取插件列表失败: {0}', [error.message]));
  } finally {
    loading.value = false;
  }
}

// 处理插件action
async function handleAction(id: string, action: string) {
  if (actionLoading.value) return;

  let loadingInstance: any = null;

  try {
    actionLoading.value = true;

    loadingInstance = await MessagePlugin.loading(t('正在处理...'));

    await postPluginAction(id, action, targetNodeId);

    MessagePlugin.success(t('处理成功'));
    await getList();
    const { pluginStateChanged } = await import('@/utils/pluginManager');
    pluginStateChanged.value = true;
  } catch (error: any) {
    console.error(error);
    MessagePlugin.error(t('操作失败: {0}', [error.message || t('未知错误')]));
  } finally {
    if (loadingInstance) {
      loadingInstance.close();
    }
    actionLoading.value = false;
  }
}

// 状态标签颜色映射
const getStatusTheme = (status: string) => {
  if (status === '已启用') return 'success';
  if (status === '已禁用') return 'default';
  if (status === '加载失败') return 'danger';
  return 'primary';
};

const resolveUrl = (path: string) => {
  if (!path) return '';
  if (path.startsWith('http')) return path;
  const { baseUrl } = userStore;
  const root = baseUrl || window.location.origin;
  return `${root}${path.startsWith('/') ? '' : '/'}${path}`;
};

// 插件更新和检查更新相关
const checkHasUpdate = (localVer: string, remoteVer: string): boolean => {
  if (!localVer || !remoteVer) return false;

  // 提取版本号
  const cleanLocal = localVer.split('-')[0];
  const cleanRemote = remoteVer.split('-')[0];

  // 对比版本号
  const localParts = cleanLocal.split('.');
  const remoteParts = cleanRemote.split('.');

  const maxLength = Math.max(localParts.length, remoteParts.length);

  for (let i = 0; i < maxLength; i++) {
    // 补0
    const l = parseInt(localParts[i] || '0', 10);
    const r = parseInt(remoteParts[i] || '0', 10);

    if (isNaN(l) || isNaN(r)) return false;

    if (r > l) return true; // 远端 > 本地，有更新
    if (r < l) return false; // 远端 < 本地，无更新
  }

  // 无更新
  return false;
};

async function checkUpdates(pluginIds: string[]) {
  try {
    const idsStr = pluginIds.join(',');
    const res = await getPluginUpdates(idsStr);

    const updateMap: Record<string, MarketPluginVersionModel & { appId: string }> = {};

    res.forEach((item) => {
      // 查找对应的本地插件当前版本
      const localPlugin = plugins.value.find((p) => p.id === item.appId);
      if (localPlugin && checkHasUpdate(localPlugin.version, item.versionName)) {
        updateMap[item.appId] = item;
      }
    });

    availableUpdates.value = updateMap;
  } catch (error) {
    console.error('检查插件更新失败:', error);
  }
}

const handleUpdate = async (pluginId: string, currentVersion: string) => {
  const updateInfo = availableUpdates.value[pluginId];
  if (!updateInfo || updateInfo.versionName === currentVersion) return;

  const executeUpdate = async () => {
    updateState.isUpdating = true;
    updateState.targetId = pluginId;
    updateState.progress = 0;
    updateState.message = t('正在请求下载...');

    const formatFileName = (appId: string) => {
      return (
        appId
          .split('-')
          .map((word) => (word.toLowerCase() === 'mslx' ? 'MSLX' : word.charAt(0).toUpperCase() + word.slice(1)))
          .join('.') + '.dll'
      );
    };
    const safeFileName = formatFileName(pluginId).replace(/[^a-zA-Z0-9_\-.]/g, '');

    try {
      const res = await postInstallPlugin(updateInfo.downloadLink, updateInfo.sha256, `${safeFileName}.new`, true, targetNodeId);
      pollUpdateStatus(res.taskId, pluginId);
    } catch (error: any) {
      updateState.isUpdating = false;
      updateState.targetId = '';
      MessagePlugin.error(t('提交更新失败: {0}', [error.message]));
    }
  };

  // 检查minSdk
  if (requiresHigherSdk(updateInfo.minSdkVersion)) {
    MessagePlugin.error(t('插件要求更高的节点版本，请先升级目标节点'));
    return;
  } else {
    // 版本兼容
    executeUpdate();
  }
};

const pollUpdateStatus = (taskId: string, pluginId: string) => {
  if (updateState.timer) clearInterval(updateState.timer);
  updateState.timer = setInterval(async () => {
    try {
      const res = await getInstallPluginStatus(taskId, targetNodeId);
      updateState.progress = res.progress;
      updateState.message = res.message;

      if (res.status === 'success') {
        clearInterval(updateState.timer);
        updateState.isUpdating = false;
        updateState.targetId = '';
        delete availableUpdates.value[pluginId]; // 移除已更新的标签

        NotificationPlugin.success({
          title: t('插件更新成功'),
          content: res.message || t('新版本插件已就绪！'),
          duration: 5000,
          closeBtn: true,
        });
        setTimeout(async () => {
          await getList(); // 重新拉取最新插件列表
          const { pluginStateChanged } = await import('@/utils/pluginManager');
          pluginStateChanged.value = true;
        }, 1500);
      } else if (res.status === 'error') {
        clearInterval(updateState.timer);
        updateState.isUpdating = false;
        updateState.targetId = '';
        MessagePlugin.error(t('更新失败: {0}', [res.message]));
      }
    } catch (error: any) {
      clearInterval(updateState.timer);
      updateState.isUpdating = false;
      updateState.targetId = '';
      MessagePlugin.error(t('查询更新进度异常: {0}', [error.message]));
    }
  }, 1000);
};

// minSdk版本对比
const currentSystemVersion = computed(() => {
  const rawVersion = targetSystemVersion.value || '';
  const match = rawVersion.match(/v?(\d+(\.\d+)+)/);
  return match ? match[1] : '0.0.0';
});

const compareVersion = (v1: string, v2: string) => {
  if (!v1 || !v2) return 0;
  const parts1 = v1.split('.').map(Number);
  const parts2 = v2.split('.').map(Number);
  const len = Math.max(parts1.length, parts2.length);
  for (let i = 0; i < len; i++) {
    const num1 = parts1[i] || 0;
    const num2 = parts2[i] || 0;
    if (num1 > num2) return 1;
    if (num1 < num2) return -1;
  }
  return 0;
};

const requiresHigherSdk = (minSdk?: string) => {
  if (!minSdk) return false;
  return compareVersion(minSdk, currentSystemVersion.value) > 0;
};

const formatChangelog = (changelog?: string) => {
  if (!changelog) return t('暂无更新日志说明。');
  return changelog.replace(/\\n/g, '\n').trim();
};

defineExpose({ getList });

onMounted(() => {
  nodeStore.fetchNodes();
  getList();
});

cleanupPluginPage(() => { if (updateState.timer) clearInterval(updateState.timer); });
</script>

<template>
  <div class="relative min-h-[400px]">
    <div v-if="loading && plugins.length === 0" class="flex flex-col items-center justify-center py-24">
      <t-loading size="medium" :text="$t('正在扫描本地已安装插件...')" />
    </div>

    <div
      v-else-if="isError"
      class="flex flex-col items-center justify-center py-16 design-card bg-white/40 dark:bg-zinc-800/40 rounded-2xl border border-red-500/20"
    >
      <result :title="$t('数据获取失败')" :tip="$t('无法获取插件元数据，请检查服务状态')" type="500">
        <t-button theme="primary" @click="getList">{{ $t('重试') }}</t-button>
      </result>
    </div>

    <div
      v-else-if="plugins.length === 0"
      class="flex flex-col items-center justify-center py-24 design-card bg-white/40 dark:bg-zinc-800/40 rounded-2xl border-2 border-dashed border-[var(--td-component-border)]"
    >
      <result :title="$t('暂无已安装的插件')" :tip="$t('当前系统目录暂无扩展，前往插件市场或上传本地插件')" type="404">
        <div class="flex items-center gap-3 mt-2">
          <t-button theme="primary" size="large" class="!rounded-xl" @click="emit('go-market')">
            <template #icon><store-icon /></template>
            {{ $t('前往插件市场') }}
          </t-button>
          <t-button theme="default" variant="outline" size="large" class="!rounded-xl" @click="emit('upload-plugin')">
            <template #icon><upload-icon /></template>
            {{ $t('上传本地插件') }}
          </t-button>
        </div>
      </result>
    </div>

    <div v-else class="flex flex-col gap-4">
      <div
        v-for="(item, index) in plugins"
        :key="item.id"
        :style="{ animationDelay: `${index * 0.05}s` }"
        class="list-item-anim design-card group bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm hover:shadow-md transition-all duration-300 p-5"
      >
        <div class="flex flex-col md:flex-row items-start md:items-center gap-5">
          <div class="shrink-0">
            <div
              class="w-16 h-16 rounded-xl border border-[var(--td-component-border)] overflow-hidden bg-zinc-50 dark:bg-zinc-900/50 flex items-center justify-center shadow-inner group-hover:shadow-md transition-shadow relative"
            >
              <img
                v-if="item.icon"
                :src="resolveUrl(item.icon)"
                class="w-full h-full object-cover"
                @error="(e) => ((e.target as HTMLImageElement).src = 'https://www.mslmc.cn/logo.png')"
              />
              <extension-icon v-else size="32px" class="text-zinc-400" />
            </div>
          </div>

          <div class="flex-grow min-w-0 flex flex-col gap-1.5">
            <div class="flex flex-wrap items-center gap-3">
              <h3 class="text-base font-bold text-[var(--td-text-color-primary)] truncate m-0 tracking-tight">
                {{ item.name }}
              </h3>

              <t-tag
                v-if="hasSlaveNodes"
                size="small"
                variant="light"
                :theme="item.supportsMultiNode === PluginMultiNodeSupport.Supported ? 'success' : item.supportsMultiNode === PluginMultiNodeSupport.Unsupported ? 'warning' : 'default'"
              >
                {{ item.supportsMultiNode === PluginMultiNodeSupport.Supported ? $t('已适配多节点') : item.supportsMultiNode === PluginMultiNodeSupport.Unsupported ? $t('仅主节点界面') : $t('多节点未验证') }}
              </t-tag>
              <!-- 动态状态标签 -->
              <t-tag size="small" :theme="getStatusTheme(item.status)" variant="light" class="!px-2 !rounded-md">
                {{ pluginStatusLabel(item.status) }}
              </t-tag>

              <t-tag size="small" variant="outline" theme="default" class="!px-2 !rounded-md">
                v{{ item.version }}
              </t-tag>
              <t-tooltip
                v-if="availableUpdates[item.id] && availableUpdates[item.id].versionName !== item.version"
              >
                <template #content>
                  <div class="whitespace-pre-wrap">
                    {{ formatChangelog(availableUpdates[item.id].changelog) }}
                  </div>
                </template>
                <t-tag
                  size="small"
                  :theme="requiresHigherSdk(availableUpdates[item.id].minSdkVersion) ? 'danger' : 'primary'"
                  variant="light"
                  class="!px-2 !rounded-md cursor-pointer hover:opacity-80"
                >
                  <template #icon><rocket-filled-icon /></template>
                  {{ $t('新版本 v{0}', [availableUpdates[item.id].versionName]) }}
                  <span v-if="requiresHigherSdk(availableUpdates[item.id].minSdkVersion)" class="ml-1 opacity-80">
                    {{ $t('(需 MSLX >= {0})', [availableUpdates[item.id].minSdkVersion]) }}
                  </span>
                </t-tag>
              </t-tooltip>
              <span class="text-xs font-mono text-[var(--td-text-color-secondary)] opacity-60 truncate"
                >ID: {{ item.id }}</span
              >
            </div>
            <p class="text-sm text-[var(--td-text-color-secondary)] m-0 leading-relaxed line-clamp-2">
              {{ item.description || $t('该插件暂无详细说明。') }}
            </p>
          </div>

          <div
            class="shrink-0 flex flex-wrap md:flex-nowrap items-center gap-6 md:pl-6 md:border-l border-dashed border-zinc-200 dark:border-zinc-700/60 mt-2 md:mt-0 pt-3 md:pt-0 border-t md:border-t-0 w-full md:w-auto"
          >
            <!-- 开发者信息 -->
            <div class="flex flex-col gap-1.5 min-w-[90px]">
              <span
                class="text-[10px] text-[var(--td-text-color-secondary)] uppercase tracking-widest font-black opacity-80"
                >DEVELOPER</span
              >
              <div class="flex items-center gap-2 text-[var(--td-text-color-primary)]">
                <user-icon size="14px" class="text-[var(--color-primary)] opacity-70" />
                <a
                  v-if="item.authorUrl"
                  :href="item.authorUrl"
                  target="_blank"
                  class="text-sm font-bold hover:text-[var(--color-primary)] transition-colors cursor-pointer decoration-none truncate max-w-[100px]"
                  >{{ item.developer }}</a
                >
                <span v-else class="text-sm font-bold truncate max-w-[100px]">{{ item.developer }}</span>
              </div>
            </div>

            <!-- 外链工具栏 -->
            <div class="flex items-center gap-2">
              <t-tooltip v-if="item.pluginUrl" :content="$t('插件主页')">
                <t-button
                  shape="square"
                  variant="text"
                  size="small"
                  :href="item.pluginUrl"
                  target="_blank"
                  class="hover:!text-[var(--color-primary)] transition-colors"
                >
                  <template #icon><link-icon /></template>
                </t-button>
              </t-tooltip>
              <t-tooltip v-if="item.authorUrl" :content="$t('开发者主页')">
                <t-button
                  shape="square"
                  variant="text"
                  size="small"
                  :href="item.authorUrl"
                  target="_blank"
                  class="hover:!text-[var(--color-primary)] transition-colors"
                >
                  <template #icon><home-icon /></template>
                </t-button>
              </t-tooltip>
            </div>

            <!-- 操作按钮区域 -->
            <div class="flex items-center gap-2 pl-4 border-l border-zinc-200 dark:border-zinc-700/60 ml-auto md:ml-0">
              <!-- 更新按钮/进度条 -->
              <div
                v-if="availableUpdates[item.id] && availableUpdates[item.id].versionName !== item.version"
                class="mr-2 border-r border-dashed border-zinc-200 dark:border-zinc-700/60 pr-4"
              >
                <!-- 正在更新时显示进度 -->
                <div
                  v-if="updateState.isUpdating && updateState.targetId === item.id"
                  class="flex flex-col items-center w-[80px]"
                >
                  <span class="text-[10px] text-[var(--td-brand-color)] mb-1 font-bold">{{ updateState.message }}</span>
                  <t-progress :percentage="updateState.progress" :label="false" size="small" class="w-full" />
                </div>

                <!-- 未更新时显示更新按钮 -->
                <t-button
                  v-else
                  size="small"
                  :theme="requiresHigherSdk(availableUpdates[item.id].minSdkVersion) ? 'danger' : 'success'"
                  variant="outline"
                  :disabled="actionLoading || updateState.isUpdating"
                  @click="handleUpdate(item.id, item.version)"
                >
                  <template #icon><download-icon /></template>
                  {{ $t('更新') }}
                </t-button>
              </div>

              <!-- 公开页面开关（仅当插件声明了 hasPublicPages 时显示） -->
              <t-tooltip
                v-if="item.hasPublicPages"
                :content="item.isPublicAccessEnabled ? $t('已开启公开访问：未登录访客可访问此插件公开页面（点击关闭）') : $t('未开启公开访问：未登录访客无法访问（点击开启）')"
              >
                <div class="flex items-center gap-1.5 px-2 py-1 rounded-lg border border-dashed border-zinc-200 dark:border-zinc-700/60 text-xs text-[var(--td-text-color-secondary)]">
                  <span class="text-xs">{{ $t('公开页面') }}</span>
                  <t-switch
                    :value="item.isPublicAccessEnabled"
                    :disabled="actionLoading"
                    size="small"
                    @change="(val) => handleAction(item.id, val ? 'enable_public' : 'disable_public')"
                  />
                </div>
              </t-tooltip>

              <!-- 启用 / 禁用 开关 -->
              <t-switch
                :value="item.status === '已启用'"
                :disabled="actionLoading"
                size="medium"
                @change="(val) => handleAction(item.id, val ? 'enable' : 'disable')"
              />

              <!-- 删除按钮 (安全气泡确认) -->
              <t-popconfirm
                :content="$t('确认要彻底删除该插件吗？')"
                theme="danger"
                placement="top-right"
                @confirm="handleAction(item.id, 'delete')"
              >
                <t-button size="small" theme="danger" variant="text" :disabled="actionLoading">
                  <template #icon><delete-icon /></template>
                </t-button>
              </t-popconfirm>
            </div>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
@reference "@/style/tailwind/index.css";
.list-item-anim {
  animation: slideUp 0.4s cubic-bezier(0.2, 0.8, 0.2, 1) backwards;
  content-visibility: auto;
  contain-intrinsic-size: auto 150px;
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
.line-clamp-2 {
  display: -webkit-box;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
  overflow: hidden;
}
:deep(.t-tag) {
  font-weight: 600;
}
.design-card {
  transition: all 0.3s ease;
}
</style>
