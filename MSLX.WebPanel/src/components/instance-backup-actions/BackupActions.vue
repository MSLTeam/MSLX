<script setup lang="ts">
import { t } from '@/i18n';
import { computed, nextTick, ref, useId } from 'vue';
import { usePreferredReducedMotion } from '@vueuse/core';
import { MessagePlugin, type GlobalConfigProvider } from 'tdesign-vue-next';
import { MoreIcon } from 'tdesign-icons-vue-next';
import { type BackupOperation, postBackupOperation } from '@/api/instance';
import { useNodeStore, useTaskStore } from '@/store';
import { getPageNodeId } from '@/utils/nodeTarget';

const props = defineProps<{
  instanceId: number;
  instanceName?: string;
  fileName: string;
  nodeId: string;
  isCurrent?: () => boolean;
}>();

const taskStore = useTaskStore();
const nodeStore = useNodeStore();
const nodeName = computed(() => props.nodeId === 'local'
  ? t('本地')
  : nodeStore.slaveNodes.find(node => node.nodeId === props.nodeId)?.nodeName || props.nodeId);
const reducedMotion = usePreferredReducedMotion();
const dialogConfig = computed<GlobalConfigProvider>(() =>
  reducedMotion.value === 'reduce' ? { animation: { exclude: ['fade'] } } : {});
const visible = ref(false);
const footer = ref<HTMLElement>();
const titleId = useId();
const submitting = ref(false);
const confirmingRestore = ref(false);
const stopMode = ref<'manual' | 'auto'>('manual');
const keepCurrent = ref(true);
let openedPath = '';
let trigger: HTMLElement | null = null;

const currentPath = () => window.location.pathname + window.location.search;
const isCurrent = () => getPageNodeId() === props.nodeId && (props.isCurrent?.() ?? true);

async function open(event: MouseEvent) {
  if (!isCurrent()) return;
  trigger = event.currentTarget as HTMLElement;
  openedPath = currentPath();
  confirmingRestore.value = false;
  stopMode.value = 'manual';
  keepCurrent.value = true;
  visible.value = true;
  await nextTick();
  focusCancel();
}

function focusCancel() {
  footer.value?.querySelector<HTMLButtonElement>('[data-backup-cancel]')?.focus();
}

function restoreFocus() {
  if (!visible.value && trigger?.isConnected) trigger.focus();
}

function wrapTab(event: KeyboardEvent) {
  const dialog = event.currentTarget as HTMLElement;
  const controls = Array.from(dialog.querySelectorAll<HTMLElement>('button, input, [tabindex]'))
    .filter(control => control.tabIndex >= 0 && !control.matches(':disabled') && control.getClientRects().length > 0);
  const first = controls[0];
  const last = controls[controls.length - 1];
  if (event.shiftKey ? event.target === first : event.target === last) {
    event.preventDefault();
    (event.shiftKey ? last : first)?.focus();
  }
}

async function confirmRestore() {
  confirmingRestore.value = true;
  await nextTick();
  focusCancel();
}

async function submit(action: BackupOperation['action']) {
  if (submitting.value) return;
  if (!isCurrent() || currentPath() !== openedPath) {
    visible.value = false;
    MessagePlugin.warning(t('页面目标已变化，请在当前备份列表重新操作'));
    return;
  }

  const { nodeId, instanceId, fileName } = props;
  const operation: BackupOperation = action === 'restore'
    ? { action, fileName, stopMode: stopMode.value, keepCurrent: keepCurrent.value }
    : { action, fileName };

  submitting.value = true;
  try {
    await postBackupOperation(instanceId, operation, nodeId);
    visible.value = false;
    if (!isCurrent()) return;
    if (taskStore.nodeId === nodeId) void taskStore.fetchTasks();
    else taskStore.nodeId = nodeId;
    MessagePlugin.success(t('已提交，可在后台任务中心查看进度'));
  } catch (error: unknown) {
    if (isCurrent()) MessagePlugin.error(error instanceof Error ? error.message : t('提交备份任务失败'));
  } finally {
    submitting.value = false;
  }
}
</script>

<template>
  <t-tooltip :content="$t('备份操作')">
    <t-button
      shape="square"
      theme="primary"
      variant="text"
      :aria-label="$t('备份操作')"
      aria-haspopup="dialog"
      :loading="submitting"
      @click="open"
    >
      <template #icon><more-icon /></template>
    </t-button>
  </t-tooltip>
  <t-config-provider :global-config="dialogConfig">
    <t-dialog
      v-model:visible="visible"
      attach="body"
      width="min(33rem, calc(100% - 2rem))"
      role="dialog"
      aria-modal="true"
      :aria-labelledby="titleId"
      :close-on-esc-keydown="!submitting"
      :close-on-overlay-click="false"
      :close-btn="false"
      :confirm-on-enter="false"
      @keydown.tab="wrapTab"
      @closed="restoreFocus"
    >
      <template #header>
        <span :id="titleId">
          {{ confirmingRestore ? $t('确认恢复原实例') : $t('备份操作') }}
        </span>
      </template>
      <div class="flex flex-col gap-3">
        <div class="text-sm [overflow-wrap:anywhere]">
          <div>{{ $t('节点 {0} · 实例 {1}', [nodeName, instanceName ? `${instanceName} (#${instanceId})` : `#${instanceId}`]) }}</div>
          <div class="font-mono">{{ fileName }}</div>
        </div>

        <template v-if="confirmingRestore">
          <p class="m-0 text-sm">{{ $t('恢复将替换当前存档。恢复完成后请手动启动实例。') }}</p>
          <p class="m-0 text-xs text-[var(--td-text-color-secondary)]">
            {{ $t('原地恢复要求备份包含与当前实例匹配的世界维度目录；若仅含部分维度或旧版结构，请改用「恢复到新目录」。') }}
          </p>
          <fieldset class="min-w-0 border-0 p-0">
            <legend class="mb-2 text-sm font-medium">{{ $t('停服方式') }}</legend>
            <t-radio-group v-model="stopMode" :name="titleId" :disabled="submitting">
              <t-radio value="manual">{{ $t('手动停服') }}</t-radio>
              <t-radio value="auto">{{ $t('自动停服') }}</t-radio>
            </t-radio-group>
          </fieldset>
          <t-checkbox v-model="keepCurrent" :disabled="submitting">{{ $t('保留恢复前的存档') }}</t-checkbox>
          <p v-if="!keepCurrent" class="m-0 text-sm text-[var(--td-error-color)]">{{ $t('恢复成功后，旧存档目录将被删除。') }}</p>
        </template>
      </div>
      <template #footer>
        <div ref="footer" class="flex-wrap">
          <t-button
            v-if="!confirmingRestore"
            variant="outline"
            :disabled="submitting"
            @click="submit('verify')"
          >{{ $t('校验备份') }}</t-button>
          <t-button
            v-if="!confirmingRestore"
            variant="outline"
            :disabled="submitting"
            @click="submit('extract')"
          >{{ $t('恢复到新目录') }}</t-button>
          <t-button
            v-if="!confirmingRestore"
            theme="danger"
            variant="outline"
            :disabled="submitting"
            @click="confirmRestore"
          >{{ $t('恢复原实例') }}</t-button>
          <t-button
            v-if="confirmingRestore"
            theme="danger"
            :loading="submitting"
            @click="submit('restore')"
          >{{ $t('确认恢复') }}</t-button>
          <t-button
            autofocus
            data-backup-cancel
            class="t-dialog__cancel"
            variant="text"
            :disabled="submitting"
            @click="visible = false"
          >{{ $t('取消') }}</t-button>
        </div>
      </template>
    </t-dialog>
  </t-config-provider>
</template>
