<script setup lang="ts">
import { t } from '@/i18n';
import { getHubUrl, getHubOptions } from '@/utils/hub';
import { computed, ref, onUnmounted, watch } from 'vue';
import {
  DownloadIcon,
  CloseIcon,
  CloudDownloadIcon,
  ErrorCircleIcon,
  CheckCircleIcon,
  StopCircleIcon,
  LinkIcon,
  InfoCircleIcon,
} from 'tdesign-icons-vue-next';
import { HubConnectionBuilder, LogLevel, HubConnection } from '@microsoft/signalr';
import { MessagePlugin } from 'tdesign-vue-next';
import { useUserStore } from '@/store';
import { postUpdateDaemon } from '@/api/update';
import { request } from '@/utils/request';
import { changeUrl } from '@/router';
import { UpdateDownloadInfoModel, UpdateInfoModel } from '@/api/model/update';

// === 接口定义 ===
interface Props {
  visible: boolean;
  updateInfo: UpdateInfoModel | null;
  downloadInfo: UpdateDownloadInfoModel | null;
  targetNodeId?: string;
  targetNodeUrl?: string;
  targetNodeName?: string;
}

const props = defineProps<Props>();
const emit = defineEmits(['close', 'skip', 'success']);
const userStore = useUserStore();

// === 状态管理 ===
const isUpdating = ref(false);
const updateProgress = ref(0);
const updateSpeed = ref('0 KB/s');
const updateStatusText = ref(t('准备中...'));
const awaitingPermission = ref(false);
const isDockerEnv = ref(false);
const hasRunningServers = ref(false);
const updateSuccess = ref(false);
const errorMessage = ref('');

// SignalR 实例
let hubConnection: HubConnection | null = null;

// 当弹窗重新打开时，重置状态
const resetErrorStates = () => {
  hasRunningServers.value = false;
  isDockerEnv.value = false;
  errorMessage.value = '';
  isUpdating.value = false;
  updateSuccess.value = false;
  updateProgress.value = 0;
};

// === 计算属性 ===
const isBeta = computed(() => props.updateInfo?.status === 'beta');

// 判断是否为 macOS
const isMacOS = computed(() => {
  const osType = userStore.userInfo?.systemInfo?.osType || '';
  return osType.includes('macOS') || osType.includes('OSX');
});

// 判断是否为 Linux
const isLinux = computed(() => {
  const osType = userStore.userInfo?.systemInfo?.osType || '';
  return osType.toLowerCase().includes('linux');
});

// === 方法 ===

// 打开外部链接
const openLink = (url: string) => {
  if (url) window.open(url, '_blank');
};

// 跳转到实例列表
const toInstanceList = () => {
  emit('close'); // 关闭弹窗
  changeUrl('/instance/list'); // 路由跳转
};

// 关闭弹窗
const handleClose = () => {
  if (isUpdating.value && !updateSuccess.value) {
    MessagePlugin.warning(t('正在更新中，请勿关闭窗口'));
    return;
  }
  stopSignalR();
  emit('close');
};

const handleSkip = () => {
  emit('skip');
};

const reloadPage = () => {
  window.location.reload();
};
watch(
  () => props.visible,
  (newVal, oldVal) => {
    if (newVal && !oldVal) {
      // 弹窗打开时重置状态
      resetErrorStates();
    }
  },
);

// === SignalR 逻辑 ===
const stopSignalR = async () => {
  if (hubConnection) {
    try {
      await hubConnection.stop();
    } catch (e) {
      console.error('Stop Hub Error:', e);
    }
    hubConnection = null;
  }
};

const startSignalR = async () => {
  await stopSignalR();

  const hubUrl = getHubUrl('/api/hubs/daemonUpdate', props.targetNodeId || 'local');

  hubConnection = new HubConnectionBuilder()
    .withUrl(hubUrl, getHubOptions(hubUrl))
    .configureLogging(LogLevel.Warning)
    .withAutomaticReconnect([0, 2000, 5000, 10000])
    .build();

  // 监听进度事件
  hubConnection.on('UpdateProgress', (data: any) => {
    updateProgress.value = data.progress || 0;
    updateSpeed.value = data.speed || '';

    // macos权限检查状态
    awaitingPermission.value = data.stage === 'permission_check';
    if (awaitingPermission.value) {
      updateStatusText.value = t('等待服务端确认权限...');
    }
    // 重启状态
    else if (data.stage === 'restarting') {
      console.log('[Update] 收到重启信号，准备轮询...');
      updateStatusText.value = t('服务正在重启...');

      stopSignalR();
      setTimeout(() => {
        startPollingPing();
      }, 3000);
    } else {
      // 普通进度状态
      updateStatusText.value = data.status || t('正在处理...');
    }
  });

  hubConnection.on('UpdateFailed', (msg: string) => {
    isUpdating.value = false;
    errorMessage.value = msg || t('更新失败');
    stopSignalR();
  });

  hubConnection.onclose((error) => {
    if (!hubConnection) return;
    // 进度满了且断开
    if (isUpdating.value && updateProgress.value >= 100) {
      setTimeout(() => {
        startPollingPing();
      }, 6000);
    } else if (error) {
      isUpdating.value = false;
      errorMessage.value = t('连接断开: {0}', [error.message]);
    }
  });

  try {
    await hubConnection.start();
  } catch (err: any) {
    errorMessage.value = t('连接更新服务失败: {0}', [err.message]);
    isUpdating.value = false;
  }
};

// === 发起自动更新 ===
const handleAutoUpdate = async () => {
  if (isUpdating.value) return;

  // 重置所有状态
  isUpdating.value = true;
  awaitingPermission.value = false;
  isDockerEnv.value = false;
  hasRunningServers.value = false;
  errorMessage.value = '';
  updateProgress.value = 0;
  updateSuccess.value = false;

  await startSignalR();

  try {
    await postUpdateDaemon(props.targetNodeId, props.targetNodeUrl);
  } catch (error: any) {
    isUpdating.value = false;
    stopSignalR();

    const msg = error.message || '';
    const reason = error.responseData?.data?.reason;

    // 旧版守护进程只返回中文提示。
    if (reason === 'container' || (!reason && (msg.includes('Docker') || msg.includes('容器')))) {
      isDockerEnv.value = true;
    } else if (reason === 'running_instances' || (!reason && msg.includes('运行') && (msg.includes('服务器') || msg.includes('实例')))) {
      hasRunningServers.value = true;
    } else {
      errorMessage.value = msg || t('请求更新失败，请检查网络或日志');
    }
  }
};

// === 轮询 Ping ===
const startPollingPing = async () => {
  awaitingPermission.value = false;
  updateStatusText.value = t('服务正在重启，请稍候...');

  const checkStatus = async () => {
    try {
      await request.get({
        url: '/api/ping',
        baseURL: props.targetNodeUrl || undefined,
        headers: props.targetNodeId && props.targetNodeId !== 'local' ? { 'x-node-id': props.targetNodeId } : {},
        timeout: 3000,
      });
      return true;
    } catch {
      return false;
    }
  };

  const maxRetries = 60;
  let retryCount = 0;

  const timer = setInterval(async () => {
    retryCount++;
    const isOnline = await checkStatus();

    if (isOnline) {
      clearInterval(timer);
      isUpdating.value = false;
      updateSuccess.value = true;
      updateStatusText.value = t('更新成功！');
      stopSignalR();
      setTimeout(() => emit('success'), 1000);
    } else if (retryCount > maxRetries) {
      clearInterval(timer);
      isUpdating.value = false;
      errorMessage.value = t('服务重启超时，请手动刷新页面检查状态。');
      stopSignalR();
    }
  }, 2000);
};

onUnmounted(() => {
  stopSignalR();
});
</script>
<template>
  <t-dialog
    :visible="props.visible"
    :header="false"
    :footer="false"
    :close-on-overlay-click="false"
    :close-btn="false"
    width="500px"
    class="update-modal"
    destroy-on-close
    attach="body"
    @close="handleClose"
  >
    <div class="flex justify-between items-start mb-5">
      <div class="flex flex-col">
        <div class="flex items-center gap-2">
          <h3 class="m-0 text-[20px] font-bold text-[var(--td-text-color-primary)] tracking-wide">
            {{ updateSuccess ? $t('更新完成') : $t('发现新版本') }}
          </h3>
          <t-tag v-if="targetNodeName" theme="primary" variant="light" class="!rounded-md font-bold">
            {{ targetNodeName }}
          </t-tag>
          <t-tag v-if="isBeta" theme="warning" variant="light-outline" class="!rounded-md !font-bold">Beta</t-tag>
          <t-tag v-else theme="success" variant="light-outline" class="!rounded-md !font-bold">Release</t-tag>
        </div>

        <div class="mt-2.5 flex items-center gap-2">
          <t-tag variant="outline" size="small" class="!font-mono !rounded-md">{{ updateInfo?.currentVersion }}</t-tag>
          <span class="text-zinc-400 font-mono font-bold">→</span>
          <t-tag theme="primary" variant="light-outline" size="small" class="!font-mono !rounded-md">{{
            updateInfo?.latestVersion
          }}</t-tag>
        </div>
      </div>
      <t-button
        v-if="!isUpdating"
        variant="text"
        shape="circle"
        class="hover:!bg-zinc-100 dark:hover:!bg-zinc-800"
        @click="handleClose"
      >
        <template #icon><close-icon /></template>
      </t-button>
    </div>

    <div class="mb-6 min-h-[120px] flex flex-col justify-center">
      <div v-if="updateSuccess" class="flex flex-col items-center text-center py-2">
        <check-circle-icon size="48px" class="text-emerald-500 mb-4 drop-shadow-sm" />
        <p class="text-base font-bold text-[var(--td-text-color-primary)] m-0 mb-1">{{ $t('MSLX守护进程端已成功更新') }}</p>
        <p class="text-sm text-[var(--td-text-color-secondary)] m-0">{{ $t('请刷新页面以加载最新功能') }}</p>
      </div>

      <div v-else-if="isDockerEnv" class="py-2">
        <t-alert theme="warning" :title="$t('检测到 Docker 环境')" class="!rounded-xl">
          <template #message>
            {{ $t('当前程序运行在') }} <b>{{ $t('Docker 容器') }}</b> {{ $t('内，不支持热更新。') }}<br />{{ $t('请使用以下命令或者参照') }}
            <b>{{ $t('官方文档') }}</b> {{ $t('更新。') }}<br />
            <t-link
              theme="primary"
              href="https://mslx.mslmc.cn/docs/install/docker/"
              target="_blank"
              class="mt-1 align-baseline"
            >
              <b>{{ $t('Docker安装/更新文档') }}</b>
            </t-link>
          </template>
        </t-alert>
        <div
          class="mt-3 bg-[#1e1e1e] text-[#d4d4d4] p-3 rounded-xl font-mono text-[13px] break-all select-all shadow-inner border border-black/20"
        >
          sudo docker compose pull && docker compose up -d <span class="text-zinc-500">{{ $t('# 指令仅适用于Compose部署') }}</span>
        </div>
      </div>

      <div v-else-if="hasRunningServers" class="flex flex-col items-center text-center py-4">
        <stop-circle-icon size="48px" class="text-amber-500 mb-3 drop-shadow-sm" />
        <p class="text-base font-bold text-[var(--td-text-color-primary)] m-0 mb-2">{{ $t('无法开始更新') }}</p>
        <p class="text-sm text-[var(--td-text-color-secondary)] m-0 leading-relaxed">
          {{ $t('检测到当前有服务器实例正在运行。') }}<br />{{ $t('为了防止数据丢失，请先停止所有实例。') }}
        </p>
      </div>

      <div
        v-else-if="awaitingPermission"
        class="flex flex-col items-center text-center py-4"
      >
        <p class="text-base font-bold text-[var(--td-text-color-primary)] m-0 mb-2">{{ $t('请在服务端确认权限') }}</p>
        <p class="text-sm text-[var(--td-text-color-secondary)] m-0 leading-relaxed">
          {{ $t('macOS 系统已弹出提示：') }}<br />
          <strong class="text-zinc-700 dark:text-zinc-300">{{ $t('“MSLX-Daemon 想要控制应用程序 终端.app”') }}</strong> <br />
          {{ $t('请务必点击') }} <strong>{{ $t('【好/OK】') }}</strong> {{ $t('以继续更新。') }}
        </p>
      </div>

      <div v-else-if="isUpdating || errorMessage" class="py-2">
        <template v-if="errorMessage">
          <div
            class="flex items-center gap-2 text-red-600 dark:text-red-400 bg-red-50 dark:bg-red-950/30 p-3.5 rounded-xl border border-red-100 dark:border-red-900/50"
          >
            <error-circle-icon class="shrink-0 text-lg" />
            <span class="text-sm font-medium">{{ errorMessage }}</span>
          </div>
        </template>
        <template v-else>
          <div class="flex justify-between items-end mb-2 text-sm">
            <span class="min-w-0 wrap-break-word font-medium text-[var(--color-primary)]">{{ updateStatusText }}</span>
            <span class="shrink-0 text-xs font-mono text-[var(--td-text-color-secondary)]">{{ updateSpeed }}</span>
          </div>
          <t-progress
            theme="plump"
            :percentage="updateProgress"
            :status="updateProgress >= 100 ? 'active' : 'success'"
          />
        </template>
      </div>

      <div v-else class="flex flex-col gap-3">
        <t-alert v-if="isMacOS" theme="warning" variant="outline" class="!rounded-xl !text-[13px] leading-relaxed">
          <template #message>
            <strong>{{ $t('macOS 用户请注意：') }}</strong><br />
            {{ $t('受 Apple 安全机制 (Gatekeeper) 限制，更新重启后应用可能无法自动启动。如遇此情况，请前往「系统设置 > 隐私与安全性」手动允许应用运行。') }}
          </template>
        </t-alert>

        <t-alert v-if="isLinux" theme="info" variant="outline" class="!rounded-xl !text-[13px] leading-relaxed">
          <template #message>
            <strong>{{ $t('Linux 用户提示：') }}</strong>
            <ul class="m-0 mt-1 pl-4 leading-relaxed opacity-90 space-y-1">
              <li>{{ $t('若启用') }} <strong>Systemd</strong> {{ $t('托管，请确保服务名称为') }} <code>mslx</code>{{ $t('，否则无法自动重启服务。') }}</li>
              <li>
                {{ $t('如果更新完成后仍然是旧版本，请尝试手动重启服务或手动更新！') }}<t-link
                  theme="primary"
                  href="https://mslx.mslmc.cn/docs/install/linux/"
                  target="_blank"
                  class="align-baseline font-bold"
                  >{{ $t('官方文档') }}</t-link
                >
              </li>
            </ul>
          </template>
        </t-alert>

        <div class="flex flex-col gap-1.5 mt-1">
          <div class="text-[13px] font-bold text-[var(--td-text-color-secondary)] tracking-wider">{{ $t('更新内容') }}</div>
          <div
            class="bg-zinc-50 dark:bg-zinc-900/50 rounded-xl p-3.5 max-h-[200px] overflow-y-auto border border-zinc-200/60 dark:border-zinc-700/50 shadow-inner custom-scrollbar"
          >
            <div class="font-mono text-[13px] leading-relaxed whitespace-pre-wrap text-zinc-700 dark:text-zinc-300">
              {{ updateInfo?.log || $t('暂无详细日志') }}
            </div>
          </div>
        </div>
        <div class="mt-4 px-1">
          <span class="text-[12px] text-zinc-400">
            <info-circle-icon size="14px" class="inline-block mr-1" />
            {{ $t('更新将自动重启守护进程，运行中的实例将被自动停止 (若停止超时将被强制结束)，建议您在更新前手动结束所有实例以保存数据。') }}
          </span>
        </div>
      </div>
    </div>

    <div v-if="!updateSuccess && !isDockerEnv && !hasRunningServers" class="flex flex-col gap-3">
      <t-button
        theme="primary"
        block
        size="large"
        :loading="isUpdating"
        :disabled="isUpdating"
        class="!rounded-xl shadow-sm"
        @click="handleAutoUpdate"
      >
        <template #icon><cloud-download-icon /></template>
        {{ isUpdating ? $t('正在更新...') : $t('立即更新') }}
      </t-button>

      <div class="grid grid-cols-1 sm:grid-cols-2 gap-3">
        <t-button
          variant="outline"
          block
          class="!rounded-xl !m-0"
          :disabled="!downloadInfo?.file || isUpdating"
          @click="openLink(downloadInfo?.file || '')"
        >
          <template #icon><download-icon /></template> {{ $t('下载新版本') }}
        </t-button>
        <t-button
          variant="dashed"
          block
          class="!rounded-xl !m-0"
          :disabled="!downloadInfo?.web || isUpdating"
          @click="openLink(downloadInfo?.web || '')"
        >
          <template #icon><link-icon /></template> {{ $t('前往下载页') }}
        </t-button>
      </div>

      <div v-if="!isUpdating" class="mt-2 flex justify-center">
        <t-popconfirm
          :content="$t('确定要跳过此版本吗？跳过后将不再提示该版本。后续可在设置中更新。')"
          theme="warning"
          @confirm="handleSkip"
        >
          <t-link
            theme="default"
            hover="color"
            size="small"
            class="!text-zinc-400 hover:!text-zinc-600 dark:hover:!text-zinc-300"
          >
            {{ $t('跳过此版本') }}
          </t-link>
        </t-popconfirm>
      </div>
    </div>

    <div v-if="updateSuccess" class="mt-4">
      <t-button theme="primary" size="large" block class="!rounded-xl shadow-sm" @click="reloadPage">{{ $t('刷新页面') }}</t-button>
    </div>

    <div v-if="isDockerEnv" class="mt-4">
      <t-button variant="outline" size="large" block class="!rounded-xl" @click="handleClose">{{ $t('我知道了') }}</t-button>
    </div>

    <div v-if="hasRunningServers" class="flex flex-col gap-3 mt-4">
      <t-button theme="primary" size="large" block class="!rounded-xl shadow-sm" @click="toInstanceList"
        >{{ $t('前往实例列表管理') }}</t-button
      >
      <t-button variant="outline" size="large" block class="!rounded-xl !m-0" @click="handleClose">{{ $t('暂不更新') }}</t-button>
    </div>
  </t-dialog>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";

:deep(.update-modal) {
  @media (max-width: 768px) {
    width: 90vw !important;
    max-width: 400px;
  }
}

/* 日志框的极简滚动条 */
.custom-scrollbar {
  scrollbar-width: thin;
  scrollbar-color: var(--td-scrollbar-color) transparent;

  &::-webkit-scrollbar {
    width: 6px;
  }
  &::-webkit-scrollbar-thumb {
    background: var(--td-scrollbar-color);
    border-radius: 4px;
  }
}
</style>
