<script setup lang="ts">
import { t } from '@/i18n';
import { confirmNodeAction } from '@/utils/nodeDialog';
import { ref, onMounted, computed } from 'vue';
import { useInstanceSettingsTarget } from '../instanceSettingsTarget';
import { MessagePlugin, type PrimaryTableCol, type TableRowData } from 'tdesign-vue-next';
import { DeleteIcon, DownloadIcon, TimeIcon, FileIcon, RefreshIcon } from 'tdesign-icons-vue-next';

// API
import { getBackupDownloadUrl, getInstanceBackupFiles, postDeleteBackupFiles } from '@/api/instance';
import { type InstanceBackupFilesModel } from '@/api/model/instance';
import { getDownloadToken } from '@/utils/scopedToken';
import BackupActions from '@/components/instance-backup-actions/BackupActions.vue';

const { instanceId, isCurrent, nodeId } = useInstanceSettingsTarget();

// 数据状态
const loading = ref(false);
const tableData = ref<InstanceBackupFilesModel[]>([]);
const selectedRowKeys = ref<string[]>([]); // 存储选中行的 rowKey

// 表格列
const columns: PrimaryTableCol<TableRowData>[] = [
  {
    colKey: 'row-select',
    type: 'multiple',
    width: 20,
    fixed: 'left',
  },
  {
    colKey: 'fileName',
    title: t('文件名'),
    ellipsis: true,
    width: 200,
  },
  {
    colKey: 'fileSizeStr',
    title: t('文件大小'),
    width: 120,
  },
  {
    colKey: 'createTime',
    title: t('备份时间'),
    width: 180,
  },
  {
    colKey: 'op',
    title: t('操作'),
    fixed: 'right',
    width: 128,
    className: 'backup-actions-cell',
  },
];

// 延迟
const delay = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

// 初始化数据
const initData = async () => {
  if (!isCurrent()) return;
  if (!instanceId) return;

  loading.value = true;
  selectedRowKeys.value = [];
  try {
    const res = await getInstanceBackupFiles(instanceId, nodeId);
    if (isCurrent()) tableData.value = res;
  } catch (e: any) {
    MessagePlugin.error(t('获取备份列表失败: {0}', [e.message]));
  } finally {
    loading.value = false;
  }
};

// --- 选择逻辑 ---
const onSelectChange = (value: (string | number)[]) => {
  selectedRowKeys.value = value as string[];
};

// --- 单个操作逻辑 ---

const handleDelete = (row: InstanceBackupFilesModel) => {
  const confirmDialog = confirmNodeAction({
    header: t('确认删除备份?'),
    body: t('您确定要永久删除文件 "{0}" 吗？此操作不可恢复。', [row.fileName]),
    theme: 'danger',
    onConfirm: async () => {
      confirmDialog.hide();
      try {
        if (!isCurrent()) return;
        await postDeleteBackupFiles(instanceId, row.fileName);
        MessagePlugin.success(t('删除成功'));
        await initData();
      } catch (e: any) {
        MessagePlugin.error(e.message || t('删除失败'));
      }
    },
    onClose: () => {
      confirmDialog.hide();
    },
  });
};

const handleDownload = async (row: InstanceBackupFilesModel) => {
  try {
    const dlToken = await getDownloadToken(nodeId);
    if (!isCurrent()) return;
    const url = getBackupDownloadUrl(instanceId, row.fileName, dlToken);
    window.open(url, '_blank');
  } catch (e: any) {
    MessagePlugin.error(t('下载失败: {0}', [e.message]));
  }
};

// --- 批量操作逻辑 ---

// 批量下载
const handleBatchDownload = async () => {
  const count = selectedRowKeys.value.length;
  if (count === 0) return;

  MessagePlugin.info(t('开始下载 {0} 个文件，请注意允许浏览器弹窗...', [count]));
  const dlToken = await getDownloadToken(nodeId);

  selectedRowKeys.value.forEach((fileName, index) => {
    setTimeout(() => {
      if (!isCurrent()) return;
      const url = getBackupDownloadUrl(instanceId, fileName, dlToken);
      window.open(url, '_blank');
    }, index * 1000);
  });
};

// 批量删除
// 批量删除
const handleBatchDelete = () => {
  const count = selectedRowKeys.value.length;
  if (count === 0) return;

  const confirmDialog = confirmNodeAction({
    header: t('确认批量删除?'),
    body: t('您选中了 {0} 个备份文件。删除后无法恢复，确定要继续吗？', [count]),
    theme: 'danger',
    onConfirm: async () => {
      confirmDialog.hide();

      loading.value = true;
      let successCount = 0;
      let failCount = 0;
      let msgInstance: any = null;

      try {
        // 遍历删除
        for (const [index, fileName] of selectedRowKeys.value.entries()) {
          if (msgInstance) {
            MessagePlugin.close(msgInstance);
          }

          msgInstance = MessagePlugin.loading(t('正在删除 {0} ({1}/{2})...', [fileName, index + 1, count]), 0);


          try {
            if (!isCurrent()) return;
            await postDeleteBackupFiles(instanceId, fileName);
            successCount++;
          } catch (e) {
            failCount++;
            console.error(`删除 ${fileName} 失败`, e);
          }

          // 服务器喝杯卡布奇诺
          if (index < count - 1) {
            await delay(800);
          }
        }
      } finally {
        if (msgInstance) {
          MessagePlugin.close(msgInstance);
        }

        loading.value = false;

        if (failCount === 0) {
          MessagePlugin.success(t('批量删除完成，共删除 {0} 个文件', [successCount]));
        } else {
          MessagePlugin.warning(t('批量操作完成：成功 {0} 个，失败 {1} 个', [successCount, failCount]));
        }

        // 刷新列表
        await initData();
      }
    },
    onClose: () => {
      confirmDialog.hide();
    },
  });
};

// 监听路由变化

onMounted(() => {
  initData();
});
</script>

<template>
  <div class="flex flex-col mx-auto">

    <div class="flex items-center gap-2 mt-5 mb-4 pb-2 border-b border-zinc-200/60 dark:border-zinc-700/60">
      <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
      <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('备份管理') }}</h2>
    </div>

    <div class="flex flex-col md:flex-row md:justify-between md:items-center py-4 pr-0 md:pr-8 gap-4 md:gap-8">

      <div class="flex-1 min-w-[200px]">
        <div class="text-sm font-bold text-[var(--td-text-color-primary)] leading-snug">{{ $t('存档快照') }}</div>
        <div class="text-xs text-[var(--td-text-color-secondary)] mt-1.5 leading-relaxed">
          {{ $t('查看和管理服务器的自动或手动备份。建议定期下载重要备份到本地保存。') }}
          <br />
          {{ $t('当前共有') }} <b class="text-zinc-700 dark:text-zinc-300">{{ tableData.length }}</b> {{ $t('个备份文件。最大保存备份文件的数量需要在实例设置中配置。') }}
        </div>
      </div>

      <div class="shrink-0 flex items-center min-h-[32px] w-full md:w-auto">
        <transition
          enter-active-class="transition-opacity duration-200 ease-out"
          enter-from-class="opacity-0"
          leave-active-class="transition-opacity duration-200 ease-in"
          leave-to-class="opacity-0"
          mode="out-in"
        >
          <div v-if="selectedRowKeys.length > 0" class="flex items-center bg-zinc-100 dark:bg-zinc-800/80 px-3 py-1.5 rounded-lg gap-3 shadow-sm w-full md:w-auto justify-between md:justify-start">
            <div class="flex items-center gap-3">
              <div class="w-[2px] h-[14px] bg-zinc-300 dark:bg-zinc-600 -mr-1"></div>
              <span class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('已选 {0} 项', [selectedRowKeys.length]) }}</span>
            </div>

            <div class="flex items-center">
              <t-button variant="text" theme="primary" class="!px-2 !h-7 !text-sm hover:!bg-[var(--color-primary)]/10 !rounded-md" @click="handleBatchDownload"> {{ $t('下载') }} </t-button>
              <t-button variant="text" theme="danger" class="!px-2 !h-7 !text-sm hover:!bg-red-500/10 !rounded-md" @click="handleBatchDelete"> {{ $t('删除') }} </t-button>
            </div>
          </div>

          <t-button v-else theme="primary" variant="outline" class="!rounded-lg shadow-sm w-full md:w-auto" @click="initData">
            <template #icon><refresh-icon /></template> {{ $t('刷新列表') }}
          </t-button>
        </transition>
      </div>
    </div>

    <div class="mt-4 border border-zinc-200/60 dark:border-zinc-700/60 rounded-xl overflow-hidden shadow-sm bg-white/50 dark:bg-zinc-900/20">
      <t-table
        row-key="fileName"
        :data="tableData"
        :columns="columns"
        :loading="loading"
        :selected-row-keys="selectedRowKeys"
        stripe
        hover
        class="custom-table"
        @select-change="onSelectChange"
      >
        <template #fileName="{ row }">
          <div class="flex items-center font-mono text-[13px] text-zinc-700 dark:text-zinc-300 break-all">
            <file-icon class="mr-1.5 text-[var(--color-primary)]" />
            <span>{{ row.fileName }}</span>
          </div>
        </template>

        <template #createTime="{ row }">
          <div class="flex items-center text-[var(--td-text-color-secondary)] text-[13px]">
            <time-icon class="mr-1.5" />
            {{ row.createTime }}
          </div>
        </template>

        <template #op="{ row }">
          <div class="inline-flex items-center gap-1">
            <backup-actions
              :instance-id="instanceId"
              :file-name="row.fileName"
              :node-id="nodeId"
              :is-current="isCurrent"
            />
            <t-tooltip :content="$t('下载备份')">
              <t-button variant="text" shape="square" theme="primary" :aria-label="$t('下载备份')" @click="handleDownload(row)">
                <template #icon><download-icon /></template>
              </t-button>
            </t-tooltip>
            <t-tooltip :content="$t('删除备份')">
              <t-button variant="text" shape="square" theme="danger" :aria-label="$t('删除备份')" @click="handleDelete(row)">
                <template #icon><delete-icon /></template>
              </t-button>
            </t-tooltip>
          </div>
        </template>

        <template #empty>
          <div class="p-8 text-center text-sm font-medium text-[var(--td-text-color-secondary)]">{{ $t('暂无备份记录') }}</div>
        </template>
      </t-table>
    </div>
  </div>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";
</style>
