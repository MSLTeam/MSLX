<script setup lang="ts">
import { t } from '@/i18n';
import { computed } from 'vue';
import { useTaskStore } from '@/store';
import {
  CheckCircleFilledIcon,
  CloseCircleFilledIcon,
  TimeFilledIcon,
  DeleteIcon,
  MinusCircleIcon,
} from 'tdesign-icons-vue-next';
import { MessagePlugin } from 'tdesign-vue-next';
import NodeSwitcher from '@/components/node-switcher/index.vue';

const props = defineProps<{
  visible: boolean;
}>();

const emit = defineEmits(['update:visible']);

const taskStore = useTaskStore();
const backupVerifyType = 9;
const backupRestoreType = 10;

const isVisible = computed({
  get: () => props.visible,
  set: (val) => emit('update:visible', val),
});

const getTaskTypeLabel = (type: number) => {
  switch (type) {
    case 0:
      return t('压缩');
    case 1:
      return t('解压');
    case 2:
      return t('下载');
    case 3:
      return t('打包');
    case 4:
      return t('插件');
    case 5:
      return t('创建');
    case 6:
      return t('更新');
    case 7:
      return t('备份');
    case 8:
      return t('同步');
    case backupVerifyType:
      return t('备份校验');
    case backupRestoreType:
      return t('备份恢复');
    default:
      return t('任务');
  }
};

const handleCancel = async (id: string) => {
  try {
    await taskStore.cancelTask(id);
    MessagePlugin.success(t('已发送取消请求'));
  } catch {
    /* empty */
  }
};

const handleDelete = async (id: string) => {
  try {
    await taskStore.deleteTask(id);
  } catch {
    /* empty */
  }
};

const handleClearFinished = async () => {
  try {
    await taskStore.clearFinished();
    MessagePlugin.success(t('已清理结束的任务'));
  } catch {
    /* empty */
  }
};
</script>

<template>
  <t-drawer v-model:visible="isVisible" :header="$t('后台任务中心')" size="350px" :footer="false">
    <div class="flex flex-col h-full">
      <div class="flex flex-wrap justify-between items-center mb-4 px-1 gap-2">
        <span class="text-sm text-[var(--td-text-color-secondary)] whitespace-nowrap">
          {{ $t('运行中:') }} <span class="text-[var(--color-primary)] font-bold">{{ taskStore.runningCount }}</span>
        </span>
        <div class="flex-1 min-w-0 flex flex-wrap justify-end items-center gap-2">
          <node-switcher width="130px" independent :model-value="taskStore.nodeId" @change="(id) => taskStore.nodeId = id" />
          <t-button variant="text" theme="primary" size="small" @click="handleClearFinished" class="px-1">
            {{ $t('清空已结束') }}
          </t-button>
        </div>
      </div>

      <div class="flex-1 overflow-y-auto space-y-3 px-1 pb-4">
        <div v-if="taskStore.tasks.length === 0" class="flex flex-col items-center justify-center h-40 text-zinc-400">
          <t-icon name="task" class="text-4xl mb-2" />
          <span class="text-sm">{{ $t('暂无后台任务') }}</span>
        </div>

        <div
          v-for="task in taskStore.tasks"
          :key="task.id"
          class="drawer-card border rounded-xl p-3 flex flex-col gap-2 relative"
        >
          <div class="flex justify-between items-start gap-2">
            <div class="flex items-center gap-2 overflow-hidden">
              <span
                class="px-1.5 py-0.5 rounded bg-[var(--color-primary-light)] text-[var(--color-primary)] text-xs font-bold shrink-0"
              >
                {{ getTaskTypeLabel(task.type) }}
              </span>
              <span class="text-sm font-bold text-[var(--td-text-color-primary)] truncate" :title="task.title">
                {{ task.title }}
              </span>
            </div>

            <div class="shrink-0 flex items-center gap-1">
              <t-button
                v-if="(task.state === 0 || task.state === 1) && task.type !== backupRestoreType"
                shape="square"
                variant="text"
                theme="danger"
                size="small"
                :title="$t('取消任务')"
                @click="handleCancel(task.id)"
              >
                <minus-circle-icon />
              </t-button>
              <t-button
                v-if="task.state >= 2"
                shape="square"
                variant="text"
                theme="default"
                size="small"
                :title="$t('清除记录')"
                @click="handleDelete(task.id)"
              >
                <delete-icon />
              </t-button>
            </div>
          </div>

          <div
            class="text-xs text-[var(--td-text-color-secondary)]"
            :class="[backupVerifyType, backupRestoreType].includes(task.type) ? '[overflow-wrap:anywhere] select-text' : 'truncate'"
          >
            {{ task.message }}
          </div>

          <details v-if="task.syncResults?.length" class="text-xs text-[var(--td-text-color-secondary)]">
            <summary class="cursor-pointer">{{ $t('同步明细') }}</summary>
            <div v-for="(item, index) in task.syncResults" :key="index" class="mt-1 break-words">
              {{ item.nodeId }} · {{ item.item === 'settings' ? $t('设置') : item.item }}{{ $t('：') }}{{ item.message || item.status }}
            </div>
          </details>
          <div class="flex items-center gap-2 mt-1">
            <div class="flex-1">
              <t-progress
                theme="line"
                :percentage="task.progress"
                :status="task.state === 3 ? 'error' : task.state === 2 ? 'success' : 'active'"
                :label="false"
              />
            </div>
            <div class="shrink-0 text-xs font-mono w-10 text-right">{{ task.progress }}%</div>
          </div>

          <div class="flex items-center gap-1 mt-1 text-xs">
            <time-filled-icon class="text-blue-500" v-if="task.state === 0 || task.state === 1" />
            <check-circle-filled-icon class="text-emerald-500" v-else-if="task.state === 2" />
            <close-circle-filled-icon class="text-red-500" v-else-if="task.state === 3" />
            <minus-circle-icon class="text-zinc-400" v-else-if="task.state === 4" />

            <span class="text-[var(--td-text-color-secondary)] font-medium">
              <template v-if="task.state === 0">{{ $t('排队中') }}</template>
              <template v-else-if="task.state === 1">{{ $t('运行中') }}</template>
              <template v-else-if="task.state === 2">{{ $t('已完成') }}</template>
              <template v-else-if="task.state === 3">{{ $t('失败') }}</template>
              <template v-else-if="task.state === 4">{{ $t('已取消') }}</template>
            </span>
          </div>
        </div>
      </div>
    </div>
  </t-drawer>
</template>

<style scoped>
@import '@/style/tailwind/index.css';
</style>
