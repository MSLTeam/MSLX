<script setup lang="ts">
import { t } from '@/i18n';
import { ref, watch, computed } from 'vue';
import { MessagePlugin } from 'tdesign-vue-next';
import { useTaskStore } from '@/store';
import { startDecompress, getDeompressStatus } from '@/api/files';

const props = defineProps<{
  visible: boolean;
  instanceId: number;
  currentPath: string;
  fileName: string;
}>();

const emit = defineEmits(['update:visible', 'success']);

const isVisible = computed({
  get: () => props.visible,
  set: (val) => emit('update:visible', val),
});

const encoding = ref('auto');
const createSubFolder = ref(true);
const hasPassword = ref(false);
const password = ref('');
const isProcessing = ref(false);
const progress = ref(0);
const statusMessage = ref('');
const taskId = ref('');
let pollTimer: number | null = null;

// Tar 不支持密码
const isTarArchive = computed(() => {
  const lower = (props.fileName || '').toLowerCase();
  return /\.(tar|tar\.gz|tgz|tar\.xz|txz|tar\.bz2|tbz2|tar\.zst)$/i.test(lower);
});

const encodingOptions = [
  { label: t('自动检测 (推荐)'), value: 'auto' },
  { label: t('UTF-8 (Linux/Mac通用)'), value: 'utf-8' },
  { label: t('GBK (Windows传统)'), value: 'gbk' },
];

const resetState = () => {
  encoding.value = 'auto';
  createSubFolder.value = true;
  hasPassword.value = false;
  password.value = '';
  isProcessing.value = false;
  progress.value = 0;
  statusMessage.value = '';
  taskId.value = '';
  if (pollTimer) {
    clearInterval(pollTimer);
    pollTimer = null;
  }
};

watch(() => props.visible, (val) => {
  if (val) resetState();
});

const stopPolling = () => {
  if (pollTimer) {
    clearInterval(pollTimer);
    pollTimer = null;
  }
};

const handleStart = async () => {
  if (isProcessing.value) return;

  if (hasPassword.value && !password.value) {
    MessagePlugin.warning(t('请填写解压密码'));
    return;
  }

  try {
    isProcessing.value = true;
    statusMessage.value = t('正在提交任务...');

    const finalPassword = hasPassword.value ? password.value : undefined;

    const res: any = await startDecompress(
      props.instanceId,
      props.fileName,
      props.currentPath,
      encoding.value,
      createSubFolder.value,
      finalPassword
    );

    if (res && res.taskId) {
      taskId.value = res.taskId;
      pollTimer = window.setInterval(pollStatus, 1000);
      useTaskStore().fetchTasks();
    } else {
      throw new Error(t('未能获取任务ID'));
    }
  } catch (error: any) {
    MessagePlugin.error(error.message || t('提交失败'));
    isProcessing.value = false;
  }
};

const pollStatus = async () => {
  if (!taskId.value) return;
  try {
    const res: any = await getDeompressStatus(taskId.value);

    progress.value = res.progress || 0;
    statusMessage.value = res.message;

    if (res.status === 'success') {
      stopPolling();
      MessagePlugin.success(t('解压成功'));
      progress.value = 100;
      setTimeout(() => {
        isVisible.value = false;
        emit('success');
      }, 800);
    } else if (res.status === 'error') {
      stopPolling();
      isProcessing.value = false;
      MessagePlugin.error(res.message || t('解压出错'));
    }
  } catch (error) {
    console.error('轮询失败', error);
  }
};

const handleClose = () => {
  if (isProcessing.value && progress.value < 100) {
    MessagePlugin.warning(t('任务已转入后台，可随时在右上角任务中心查看'));
  }
  stopPolling();
  isVisible.value = false;
};
</script>

<template>
  <t-dialog
    v-model:visible="isVisible"
    :header="$t('解压文件')"
    :footer="false"
    :close-on-overlay-click="!isProcessing"
    :on-close="handleClose"
    width="480px"
  >
    <div class="flex flex-col gap-5 py-2">

      <div class="bg-zinc-50 dark:bg-zinc-800/40 p-3 rounded-xl border border-zinc-200/60 dark:border-zinc-700/60 flex items-start text-[13px] shadow-inner">
        <span class="text-[var(--td-text-color-secondary)] min-w-[70px] shrink-0 pt-0.5">{{ $t('目标文件：') }}</span>
        <span class="font-medium font-mono text-[var(--td-text-color-primary)] break-all leading-relaxed">{{ fileName }}</span>
      </div>

      <div class="flex flex-col gap-2" v-if="!isProcessing">
        <span class="text-sm font-medium text-[var(--td-text-color-primary)]">{{ $t('文件名编码') }}</span>
        <t-select v-model="encoding" :options="encodingOptions" class="!rounded-lg shadow-sm" />
      </div>

      <div class="flex justify-between items-center py-1" v-if="!isProcessing">
        <div class="flex flex-col gap-1 pr-4">
          <span class="text-sm font-medium text-[var(--td-text-color-primary)]">{{ $t('创建同名文件夹') }}</span>
          <span class="text-xs text-[var(--td-text-color-secondary)]">{{ $t('推荐开启，防止文件散乱在当前目录') }}</span>
        </div>
        <t-switch v-model="createSubFolder" size="large" class="shrink-0" />
      </div>
      
      <div class="flex justify-between items-center py-1" v-if="!isProcessing && !isTarArchive">
        <div class="flex flex-col gap-1 pr-4">
          <span class="text-sm font-medium text-[var(--td-text-color-primary)]">{{ $t('该文件有密码') }}</span>
          <span class="text-xs text-[var(--td-text-color-secondary)]">{{ $t('开启后输入密码以解密压缩包') }}</span>
        </div>
        <t-switch v-model="hasPassword" size="large" class="shrink-0" />
      </div>

      <div class="flex flex-col gap-2" v-if="!isProcessing && !isTarArchive && hasPassword">
        <span class="text-sm font-medium text-[var(--td-text-color-primary)]">{{ $t('解压密码') }}</span>
        <t-input
          v-model="password"
          type="password"
          :placeholder="$t('请输入解压密码')"
          class="!rounded-lg shadow-sm"
          clearable
          @enter="handleStart"
        />
      </div>

      <div class="py-2" v-if="isProcessing">
        <div class="flex justify-between items-center mb-2 text-[13px] text-[var(--color-primary)] font-medium">
          <span class="truncate pr-4">{{ statusMessage }}</span>
          <span class="font-mono font-bold shrink-0">{{ progress }}%</span>
        </div>
        <t-progress
          theme="line"
          :percentage="progress"
          :label="false"
          :status="progress === 100 ? 'success' : 'active'"
        />
      </div>

      <div class="flex justify-end gap-3 mt-2" v-if="!isProcessing">
        <t-button variant="outline" class="!rounded-lg hover:!bg-zinc-100 dark:hover:!bg-zinc-800" @click="handleClose">{{ $t('取消') }}</t-button>
        <t-button theme="primary" class="!rounded-lg shadow-sm" @click="handleStart">{{ $t('开始解压') }}</t-button>
      </div>

      <div class="flex justify-center mt-2 w-full" v-if="isProcessing">
        <t-button variant="outline" size="small" class="!rounded-lg" @click="handleClose">
          {{ $t('转入后台运行') }}
        </t-button>
      </div>

    </div>
  </t-dialog>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";
</style>
