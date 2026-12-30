// src/store/update.ts
import { t } from '@/i18n';
import { defineStore } from 'pinia';
import { ref } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import { getDaemonUpdateInfo, getDaemonUpdateDownloadInfo } from '@/api/update';
import type { UpdateInfoModel, UpdateDownloadInfoModel } from '@/api/model/update';
import { useUserStore } from '@/store';
import { getPageNodeId, getNodeTarget } from '@/utils/nodeTarget';

export const useUpdateStore = defineStore('update', () => {
  // === State ===
  const showUpdateModal = ref(false);
  const updateInfo = ref<UpdateInfoModel | null>(null);
  const downloadInfo = ref<UpdateDownloadInfoModel | null>(null);
  const loading = ref(false);
  const targetNodeId = ref('local');
  let checkVersion = 0; // 检查更新时的 loading 状态

  // === Actions ===

  /**
   * 检查更新
   * @param force 是否强制检查
   */
  const checkAppUpdate = async (force = false, nodeId = 'local') => {
    const userStore = useUserStore();
    if (!userStore.isAdmin) return;
    if (loading.value) return;
    loading.value = true;
    const attempt = ++checkVersion;
    const pageNodeId = getPageNodeId();
    targetNodeId.value = nodeId;

    try {
      // 获取版本信息
      const res = await getDaemonUpdateInfo(nodeId, getNodeTarget(nodeId).baseUrl);
      if (attempt !== checkVersion || pageNodeId !== getPageNodeId()) return;
      const data = res as unknown as UpdateInfoModel;

      if (data?.environment === 'desktop-bundle') {
        // macOS App 内置 Daemon 由 Desktop 的应用更新机制统一管理。
        showUpdateModal.value = false;
        updateInfo.value = null;
        downloadInfo.value = null;
        return;
      }

      if (data && data.needUpdate) {
        // 检查是否跳过
        if (!force) {
          const skippedVersion = localStorage.getItem('mslx-skip-version');
          if (skippedVersion === data.latestVersion) {
            console.log(`[Update] 用户已跳过版本 ${data.latestVersion}`);
            return;
          }
        }

        updateInfo.value = data;

        // 获取下载链接
        try {
          const dlRes = await getDaemonUpdateDownloadInfo(nodeId, getNodeTarget(nodeId).baseUrl);
          downloadInfo.value = dlRes as unknown as UpdateDownloadInfoModel;
        } catch (e) {
          console.error('获取下载链接失败', e);
          downloadInfo.value = { web: '', file: '' };
        }

        // 弹窗
        if (attempt !== checkVersion || pageNodeId !== getPageNodeId()) return;
        showUpdateModal.value = true;

        if (force) {
          MessagePlugin.success(t('发现新版本！'));
        }
      } else {
        if (force) {
          if (data.environment === 'fnos') {
            MessagePlugin.success(t('请前往飞牛应用商店检查更新！'));
          } else {
            MessagePlugin.success(t('当前已是最新版本'));
          }
        }
      }
    } catch (error) {
      console.error('[Update] 检查更新失败:', error);
      if (force) {
        MessagePlugin.error(t('检查更新失败，请检查网络日志'));
      }
    } finally {
      loading.value = false;
    }
  };

  // 处理“跳过此版本”
  const handleSkipVersion = () => {
    if (updateInfo.value?.latestVersion) {
      localStorage.setItem('mslx-skip-version', updateInfo.value.latestVersion);
      MessagePlugin.success(t('已跳过该版本，下次将不再提醒'));
      showUpdateModal.value = false;
    }
  };

  return {
    showUpdateModal,
    targetNodeId,
    updateInfo,
    downloadInfo,
    loading,
    checkAppUpdate,
    handleSkipVersion,
  };
});
