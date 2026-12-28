<script setup lang="ts">
import { t } from '@/i18n';
import { confirmNodeAction } from '@/utils/nodeDialog';
import { ref, computed, onMounted, watch } from 'vue';
import { MessagePlugin, type FormRules, type FormInstanceFunctions } from 'tdesign-vue-next';
import {
  CloudIcon,
  ServerIcon,
  TimeIcon,
  AddIcon,
  EditIcon,
  DeleteIcon,
  RefreshIcon,
  CodeIcon,
  PlayCircleIcon,
  StopCircleIcon,
  NotificationIcon,
} from 'tdesign-icons-vue-next';
import { useInstanceListStore, useUserStore, useNodeStore } from '@/store';
import { getAllCronTasks, addCronTask, updateCronTask, deleteCronTask } from '@/api/cronTasks';
import { CronTaskItemModel } from '@/api/model/cronTasks';

import CronGenerator from '@/pages/instance/console/components/settingsComponents/CronGenerator.vue';
import NodeSwitcher from '@/components/node-switcher/index.vue';
import { COMMON_COMMAND_PRESETS, shiftCronMinutes, generateAdvanceNoticePayload } from '@/utils/cronHelper';

const instanceStore = useInstanceListStore();
const nodeStore = useNodeStore();

// --- 状态管理 ---
const loading = ref(false);
const rawTasks = ref<CronTaskItemModel[]>([]);

const handleNodeChange = () => {
  fetchData();
};

watch(
  () => nodeStore.activeNodeId,
  () => {
    fetchData();
  },
);
const selectedRowKeys = ref<Record<number, string[]>>({}); // 存储每个实例选中的任务 ID 为 Key

// 弹窗表单状态
const formVisible = ref(false);
const isEdit = ref(false);
const submitLoading = ref(false);
const formRef = ref<FormInstanceFunctions | null>(null);
const showCronGen = ref(false);

const userStore = useUserStore();

const formData = ref({
  id: '',
  instanceId: undefined as number | undefined,
  name: '',
  cron: '',
  type: 'command',
  payload: '',
  enable: true,
  runWhenOffline: true,
});

const taskTypeOptions = computed(() => {
  const options = [
    { label: t('发送命令 (Command)'), value: 'command' },
    { label: t('备份存档 (Backup)'), value: 'backup' },
    { label: t('开启服务器 (Start)'), value: 'start' },
    { label: t('停止服务器 (Stop)'), value: 'stop' },
    { label: t('重启服务器 (Restart)'), value: 'restart' },
  ];
  if (userStore.isAdmin) {
    options.push({ label: t('执行脚本 (Shell Command)'), value: 'shell' });
  }
  return options;
});

const rules: FormRules = {
  instanceId: [{ required: true, message: t('请选择归属实例'), trigger: 'change' }],
  name: [{ required: true, message: t('必填'), trigger: 'blur' }],
  cron: [{ required: true, message: t('必填'), trigger: 'blur' }],
  type: [{ required: true, message: t('必选'), trigger: 'change' }],
  payload: [
    {
      validator: (val) => {
        if (
          (formData.value.type === 'command' || formData.value.type === 'restart' || formData.value.type === 'shell') &&
          !val
        ) {
          return { result: false, message: t('此类型下内容不能为空'), type: 'error' };
        }
        return true;
      },
      trigger: 'blur',
    },
  ],
};

// 表格列定义
const columns = [
  { colKey: 'row-select', type: 'multiple', width: 36 },
  { colKey: 'name', title: t('任务名称'), ellipsis: true },
  { colKey: 'type', title: t('类型'), width: 100 },
  { colKey: 'cron', title: t('Cron 规则'), width: 125 },
  { colKey: 'payload', title: t('执行参数'), ellipsis: true },
  { colKey: 'enable', title: t('状态'), width: 70 },
  { colKey: 'op', title: t('操作'), width: 195 },
];

const instanceOptions = computed(() => {
  return instanceStore.instanceList.map((inst) => ({
    label: `[${inst.id}] ${inst.name}`,
    value: inst.id,
  }));
});

// --- 数据归集 ---
const groupedInstances = computed(() => {
  const list = instanceStore.instanceList.map((inst) => {
    // 过滤出属于当前实例的任务
    const tasks = rawTasks.value.filter((t) => t.instanceId === inst.id);
    return {
      id: inst.id,
      name: inst.name,
      core: inst.core,
      tasks: tasks,
    };
  });

  // 排序：有任务的排前面
  return list.sort((a, b) => {
    const aHas = a.tasks && a.tasks.length > 0;
    const bHas = b.tasks && b.tasks.length > 0;
    if (aHas && !bHas) return -1;
    if (!aHas && bHas) return 1;
    return a.id - b.id;
  });
});

// --- 方法 ---

const fetchData = async () => {
  loading.value = true;
  try {
    await instanceStore.refreshInstanceList();
    const res = await getAllCronTasks();
    rawTasks.value = res || [];
  } catch (error: any) {
    MessagePlugin.error(t('获取任务列表失败: {0}', [error.message || t('未知错误')]));
  } finally {
    loading.value = false;
  }
};

// 打开新增弹窗
const handleAdd = (instanceId?: number) => {
  isEdit.value = false;
  formData.value = {
    id: '',
    instanceId: instanceId,
    name: '',
    cron: '',
    type: 'command',
    payload: '',
    enable: true,
    runWhenOffline: true,
  };
  formVisible.value = true;
};

// 打开编辑弹窗
const handleEdit = (item: CronTaskItemModel) => {
  isEdit.value = true;
  formData.value = {
    id: item.id,
    instanceId: item.instanceId,
    name: item.name,
    cron: item.cron,
    type: item.type.toLowerCase(),
    payload: item.payload,
    enable: item.enable,
    runWhenOffline: item.runWhenOffline ?? true,
  };
  formVisible.value = true;
};

// 提交表单
const onDialogConfirm = async () => {
  const result = await formRef.value?.validate();
  if (result !== true) return;

  submitLoading.value = true;
  try {
    const { instanceId, id, name, cron, payload, type, enable, runWhenOffline } = formData.value;
    if (isEdit.value) {
      await updateCronTask(instanceId as number, id, name, cron, payload, type, enable, runWhenOffline);
      MessagePlugin.success(t('更新成功'));
    } else {
      await addCronTask(instanceId as number, name, cron, payload, type, enable, runWhenOffline);
      MessagePlugin.success(t('创建成功'));
    }
    formVisible.value = false;
    await fetchData();
  } catch (error: any) {
    MessagePlugin.error(t('保存失败: {0}', [error.message || t('未知错误')]));
  } finally {
    submitLoading.value = false;
  }
};

// 切换启停状态
const handleToggleEnable = async (item: CronTaskItemModel, val: boolean) => {
  try {
    await updateCronTask(
      item.instanceId,
      item.id,
      item.name,
      item.cron,
      item.payload,
      item.type,
      val,
      item.runWhenOffline ?? true,
    );
    MessagePlugin.success(t('任务 [{0}] 已{1}', [item.name, val ? t('启用') : t('暂停')]));
    item.enable = val;
  } catch (error: any) {
    MessagePlugin.error(t('状态更新失败: {0}', [error.message || t('未知错误')]));
    await fetchData();
  }
};

// 删除逻辑
const processDelete = async (instanceId: number, taskIds: string[]) => {
  const confirmDialog = confirmNodeAction({
    header: t('确认删除'),
    body: t('确定要删除选中的 {0} 个定时任务吗？此操作不可恢复。', [taskIds.length]),
    theme: 'danger',
    onConfirm: async () => {
      confirmDialog.hide();
      const msg = MessagePlugin.loading(t('正在删除中...'));
      try {
        const promises = taskIds.map((id) => deleteCronTask(id));
        await Promise.all(promises);

        MessagePlugin.success(t('删除成功'));
        if (selectedRowKeys.value[instanceId]) {
          selectedRowKeys.value[instanceId] = [];
        }
        await fetchData();
      } catch (error: any) {
        MessagePlugin.error(t('部分任务删除失败，请重试: {0}', [error.message]));
      } finally {
        MessagePlugin.close(msg);
      }
    },
  });
};

const handleDeleteOne = (instanceId: number, id: string) => {
  processDelete(instanceId, [id]);
};

const handleBatchDelete = (instanceId: number) => {
  const selected = selectedRowKeys.value[instanceId];
  if (!selected || selected.length === 0) {
    MessagePlugin.warning(t('请先选择要删除的任务'));
    return;
  }
  processDelete(instanceId, selected);
};

// 表格选中事件
const onSelectChange = (value: string[], { _row }: any, instanceId: number) => {
  selectedRowKeys.value = {
    ...selectedRowKeys.value,
    [instanceId]: value,
  };
};

const onCronGenerated = (cron: string) => {
  formData.value.cron = cron;
};

const applyCommandPreset = (presetCommand: string) => {
  formData.value.payload = presetCommand;
  MessagePlugin.success(t('已填入常用指令预设'));
};

// --- 提前提醒任务状态与方法 ---
const showAdvanceModal = ref(false);
const advanceLoading = ref(false);
const advanceTargetTask = ref<CronTaskItemModel | null>(null);
const advanceMinutes = ref(10);
const advanceTemplateType = ref<'title' | 'tellraw' | 'say'>('say');
const advanceForm = ref({
  name: '',
  cron: '',
  payload: '',
});

const handleOpenAdvance = (task: CronTaskItemModel) => {
  advanceTargetTask.value = task;
  advanceMinutes.value = 10;
  advanceTemplateType.value = 'say';
  updateAdvanceFormPreview();
  showAdvanceModal.value = true;
};

const updateAdvanceFormPreview = () => {
  if (!advanceTargetTask.value) return;
  const shifted = shiftCronMinutes(advanceTargetTask.value.cron, advanceMinutes.value);
  advanceForm.value.name = t('[提前{0}分钟提醒] {1}', [advanceMinutes.value, advanceTargetTask.value.name]);
  // 算不出来就让用户自己填
  advanceForm.value.cron = shifted || '';
  advanceForm.value.payload = generateAdvanceNoticePayload(
    advanceTemplateType.value,
    advanceMinutes.value,
    advanceTargetTask.value.type,
    advanceTargetTask.value.name,
  );
};

const handleConfirmCreateAdvance = async () => {
  if (!advanceForm.value.name || !advanceForm.value.cron || !advanceTargetTask.value) {
    MessagePlugin.warning(t('任务名称与 Cron 规则不能为空'));
    return;
  }
  if (advanceForm.value.cron.trim() === advanceTargetTask.value.cron.trim()) {
    MessagePlugin.warning(t('提醒任务的触发时间不能与原任务完全一致，请修改 Cron'));
    return;
  }
  advanceLoading.value = true;
  try {
    await addCronTask(
      advanceTargetTask.value.instanceId,
      advanceForm.value.name,
      advanceForm.value.cron,
      advanceForm.value.payload,
      'command',
      true,
      true,
    );
    MessagePlugin.success(t('提前提醒任务创建成功'));
    showAdvanceModal.value = false;
    fetchData();
  } catch (e: any) {
    MessagePlugin.error(e.message || t('创建提前提醒任务失败'));
  } finally {
    advanceLoading.value = false;
  }
};

// 工具函数
const getIconByType = (type: string) => {
  const t = type.toLowerCase();
  if (t === 'start') return PlayCircleIcon;
  if (t === 'stop') return StopCircleIcon;
  if (t === 'restart') return RefreshIcon;
  if (t === 'shell') return CodeIcon;
  return CodeIcon;
};
const getColorByType = (type: string) => {
  const t = type.toLowerCase();
  if (t === 'start') return 'success';
  if (t === 'stop') return 'danger';
  if (t === 'restart') return 'warning';
  if (t === 'shell') return 'default';
  return 'primary';
};

onMounted(() => {
  fetchData();
});
</script>

<template>
  <div class="mx-auto flex flex-col gap-6 text-[var(--td-text-color-primary)] pb-5">
    <div
      class="design-card flex flex-col sm:flex-row sm:items-center justify-between gap-4 p-5 bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm text-left"
    >
      <div class="flex flex-col gap-1 items-start">
        <h2 class="text-lg font-bold tracking-tight text-[var(--td-text-color-primary)] m-0">{{ $t('全局定时任务管理') }}</h2>
        <p class="text-sm text-[var(--td-text-color-secondary)] m-0">
          {{ $t('集中管理所有服务器实例的 Cron 定时计划与调度策略') }}
        </p>
      </div>

      <div class="flex items-center gap-3">
        <node-switcher @change="handleNodeChange" />
        <t-button variant="dashed" :loading="loading" @click="fetchData">
          <template #icon><refresh-icon /></template>
          {{ $t('刷新列表') }}
        </t-button>
        <t-button v-if="userStore.isAdmin" theme="primary" @click="handleAdd()">
          <template #icon><add-icon /></template>
          {{ $t('新增任务') }}
        </t-button>
      </div>
    </div>

    <div class="relative min-h-[400px]">
      <div v-if="loading && groupedInstances.length === 0" class="flex justify-center items-center py-24">
        <t-loading :text="$t('加载数据中...')" size="small"></t-loading>
      </div>

      <template v-else-if="groupedInstances.length > 0">
        <div class="flex flex-col gap-5">
          <div
            v-for="(instance, index) in groupedInstances"
            :key="instance.id"
            class="list-item-anim"
            :style="{ animationDelay: `${index * 0.05}s` }"
          >
            <div
              class="design-card flex flex-col bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm transition-all duration-300 hover:border-[var(--color-primary)]/30"
              :class="{ 'opacity-80': !instance.tasks?.length }"
            >
              <div
                class="flex flex-col sm:flex-row sm:items-center justify-between gap-4 p-5 border-b border-dashed border-zinc-200 dark:border-zinc-700/60"
              >
                <div class="flex flex-col sm:flex-row sm:items-center gap-3">
                  <t-tag theme="primary" variant="light" shape="round" class="!px-3 !font-mono font-bold tracking-wider"
                    >ID: {{ instance.id }}</t-tag
                  >
                  <div class="flex items-center gap-3">
                    <h3
                      class="text-base font-bold text-[var(--td-text-color-primary)] flex items-center gap-2 m-0 tracking-tight"
                    >
                      <server-icon class="text-[var(--td-text-color-secondary)] shrink-0" />
                      {{ instance.name }}
                    </h3>
                    <span
                      class="flex items-center gap-1.5 px-2.5 py-1 rounded-lg bg-zinc-100 dark:bg-zinc-800 text-xs text-[var(--td-text-color-secondary)] font-medium border border-[var(--td-component-border)]"
                    >
                      <cloud-icon size="14px" class="opacity-80" />
                      {{ instance.core }}
                    </span>
                  </div>
                </div>

                <div class="flex items-center gap-2">
                  <t-button
                    size="small"
                    variant="outline"
                    class="!border-zinc-200 dark:!border-zinc-700 !text-zinc-600 dark:!text-zinc-400 hover:!text-[var(--color-primary)] hover:!border-[var(--color-primary)] bg-white/50 dark:bg-zinc-900/50"
                    @click="handleAdd(instance.id)"
                  >
                    <template #icon><add-icon /></template> {{ $t('添加任务') }}
                  </t-button>
                  <t-tag
                    v-if="instance.tasks?.length"
                    theme="success"
                    variant="light"
                    shape="round"
                    class="!px-3 !font-medium"
                  >
                    {{ $t('{0} 个任务', [instance.tasks.length]) }}
                  </t-tag>
                  <t-tag
                    v-else
                    theme="default"
                    variant="light"
                    shape="round"
                    class="!px-3 !text-zinc-400 !bg-zinc-100 dark:!bg-zinc-800"
                    >{{ $t('无任务') }}</t-tag
                  >
                </div>
              </div>

              <div class="p-5">
                <div v-if="instance.tasks?.length" class="flex flex-col gap-3">
                  <div
                    v-if="selectedRowKeys[instance.id]?.length > 0"
                    class="flex items-center gap-3 p-2 px-4 bg-red-500/10 border border-red-500/20 rounded-xl mb-1 transition-all"
                  >
                    <span class="text-xs font-medium text-red-600 dark:text-red-400"
                      >{{ $t('已选 {0} 项', [selectedRowKeys[instance.id].length]) }}</span
                    >
                    <t-button
                      theme="danger"
                      variant="text"
                      size="small"
                      class="!h-auto !py-1 hover:!bg-red-500/20"
                      @click="handleBatchDelete(instance.id)"
                    >
                      {{ $t('批量删除') }}
                    </t-button>
                  </div>

                  <t-table
                    row-key="id"
                    :data="instance.tasks"
                    :columns="columns as any"
                    :selected-row-keys="selectedRowKeys[instance.id] || []"
                    size="small"
                    :hover="true"
                    :pagination="instance.tasks.length > 5 ? { pageSize: 5 } : null"
                    @select-change="(val, ctx) => onSelectChange(val as any, ctx, instance.id)"
                  >
                    <template #name="{ row }">
                      <div class="flex items-center gap-2">
                        <time-icon class="text-[var(--color-primary)] opacity-90 shrink-0" />
                        <span class="font-medium text-[var(--td-text-color-primary)] truncate" :title="row.name">{{
                          row.name
                        }}</span>
                      </div>
                    </template>

                    <template #type="{ row }">
                      <div class="flex items-center">
                        <t-tag
                          size="small"
                          variant="light"
                          :theme="getColorByType(row.type)"
                          class="!rounded-md !px-2 font-medium !inline-flex !items-center !justify-center !w-fit"
                        >
                          <template #icon>
                            <component :is="getIconByType(row.type)" class="opacity-80 shrink-0" />
                          </template>
                          {{ row.type.toUpperCase() }}
                        </t-tag>
                      </div>
                    </template>

                    <template #cron="{ row }">
                      <span
                        class="font-mono text-xs text-[var(--td-text-color-secondary)] bg-zinc-100 dark:bg-zinc-900 px-2.5 py-1 rounded-md border border-[var(--td-component-border)]"
                      >
                        {{ row.cron }}
                      </span>
                    </template>

                    <template #enable="{ row }">
                      <t-switch
                        :value="row.enable"
                        size="small"
                        @change="(val) => handleToggleEnable(row, val as boolean)"
                      />
                    </template>

                    <template #op="{ row }">
                      <div class="flex items-center gap-1 shrink-0">
                        <t-button
                          v-if="['stop', 'restart'].includes(row.type.toLowerCase())"
                          theme="primary"
                          variant="text"
                          size="small"
                          class="!px-1.5 hover:!bg-[var(--color-primary)]/10 shrink-0"
                          @click="handleOpenAdvance(row)"
                        >
                          <template #icon><notification-icon class="shrink-0" /></template> {{ $t('提醒') }}
                        </t-button>
                        <t-button
                          theme="primary"
                          variant="text"
                          size="small"
                          class="!px-1.5 hover:!bg-[var(--color-primary)]/10 shrink-0"
                          @click="handleEdit(row)"
                        >
                          <template #icon><edit-icon class="shrink-0" /></template> {{ $t('编辑') }}
                        </t-button>
                        <t-button
                          theme="danger"
                          variant="text"
                          size="small"
                          class="!px-1.5 hover:!bg-red-500/10 shrink-0"
                          @click="handleDeleteOne(instance.id, row.id)"
                        >
                          <template #icon><delete-icon class="shrink-0" /></template> {{ $t('删除') }}
                        </t-button>
                      </div>
                    </template>
                  </t-table>
                </div>

                <div v-else class="flex flex-col items-center justify-center py-12">
                  <span
                    class="text-sm font-medium text-[var(--td-text-color-secondary)] bg-zinc-50 dark:bg-zinc-800/50 px-4 py-2 rounded-full border border-[var(--td-component-border)]"
                  >
                    {{ $t('当前实例暂无定时任务安排') }}
                  </span>
                </div>
              </div>
            </div>
          </div>
        </div>
      </template>

      <div
        v-else
        class="flex flex-col items-center justify-center py-24 bg-white/40 dark:bg-zinc-800/40 rounded-2xl border-2 border-dashed border-[var(--td-component-border)]"
      >
        <t-empty class="!bg-transparent" :description="$t('尚未配置任何实例定时任务')" />
      </div>
    </div>

    <t-dialog
      v-model:visible="formVisible"
      :header="isEdit ? $t('编辑定时任务') : $t('新增定时任务')"
      width="600px"
      :confirm-btn="{ content: $t('保存配置'), theme: 'primary', loading: submitLoading }"
      placement="center"
      :on-confirm="onDialogConfirm"
    >
      <t-form ref="formRef" :data="formData" :rules="rules" label-align="top" class="mt-4">
        <t-form-item :label="$t('归属实例')" name="instanceId">
          <t-select
            v-model="formData.instanceId"
            :options="instanceOptions"
            :placeholder="$t('请选择要执行该任务的服务器实例')"
            filterable
            :disabled="!!isEdit"
          />
        </t-form-item>

        <t-form-item :label="$t('任务名称')" name="name">
          <t-input v-model="formData.name" :placeholder="$t('请输入任务名称，例如：凌晨自动重启')" />
        </t-form-item>

        <t-form-item :label="$t('触发规则 (Cron 表达式)')" name="cron">
          <t-input v-model="formData.cron" :placeholder="$t('例如: 0 0 4 * * ?')">
            <template #suffix>
              <t-button variant="text" theme="primary" size="small" class="!h-auto !py-1" @click="showCronGen = true">
                {{ $t('生成器') }}
              </t-button>
            </template>
          </t-input>
        </t-form-item>

        <t-form-item :label="$t('执行操作类型')" name="type">
          <t-select v-model="formData.type" :options="taskTypeOptions" />
        </t-form-item>

        <t-form-item
          v-if="formData.type === 'command' || formData.type === 'restart' || formData.type === 'shell'"
          :label="
            formData.type === 'restart'
              ? $t('重启提示语（系统将在重启前60秒自动广播预警并倒计时）')
              : formData.type === 'shell'
                ? $t('执行宿主机 Shell 命令')
                : $t('控制台执行命令')
          "
          name="payload"
        >
          <div class="flex flex-col gap-2 w-full">
            <div v-if="formData.type === 'command'" class="flex flex-wrap items-center gap-1.5 mb-1">
              <span class="text-xs text-[var(--td-text-color-secondary)] mr-1">{{ $t('快捷预设:') }}</span>
              <t-tag
                v-for="preset in COMMON_COMMAND_PRESETS"
                :key="preset.label"
                size="small"
                variant="light"
                theme="primary"
                class="cursor-pointer hover:opacity-80 !rounded-md"
                @click="applyCommandPreset(preset.command)"
              >
                {{ preset.label }}
              </t-tag>
            </div>
            <t-textarea
              v-model="formData.payload"
              :autosize="{ minRows: 2, maxRows: 5 }"
              :placeholder="$t('请输入执行内容...')"
            />
          </div>
        </t-form-item>

        <t-form-item :label="$t('初始状态')" name="enable">
          <div class="flex flex-col gap-3 w-full">
            <div
              class="flex items-center gap-3 bg-zinc-50 dark:bg-zinc-800/50 p-3 rounded-xl border border-[var(--td-component-border)] w-full mt-1"
            >
              <t-switch v-model="formData.enable" />
              <span class="text-xs font-medium text-[var(--td-text-color-secondary)]">
                {{ formData.enable ? $t('保存后立即生效运行') : $t('保存后处于暂停状态') }}
              </span>
            </div>

            <div
              v-if="formData.type === 'shell'"
              class="flex items-center gap-3 bg-zinc-50 dark:bg-zinc-800/50 p-3 rounded-xl border border-[var(--td-component-border)] w-full"
            >
              <t-switch v-model="formData.runWhenOffline" />
              <span class="text-xs font-medium text-[var(--td-text-color-secondary)]">
                {{ formData.runWhenOffline ? $t('实例未运行时，也会执行该命令') : $t('仅在实例运行时执行') }}
              </span>
            </div>
          </div>
        </t-form-item>
      </t-form>
    </t-dialog>

    <cron-generator v-model:visible="showCronGen" :initial-value="formData.cron" @confirm="onCronGenerated" />

    <!-- 创建提前提醒任务弹窗 -->
    <t-dialog
      v-model:visible="showAdvanceModal"
      :header="$t('快速创建提前提醒任务')"
      width="600px"
      :confirm-btn="{ content: $t('立即创建'), theme: 'primary', loading: advanceLoading, disabled: !advanceForm.cron }"
      placement="center"
      attach="body"
      @confirm="handleConfirmCreateAdvance"
    >
      <div v-if="advanceTargetTask" class="flex flex-col gap-4 mt-2">
        <div
          class="p-3 bg-zinc-50 dark:bg-zinc-800/50 rounded-xl border border-[var(--td-component-border)] flex items-center justify-between text-xs"
        >
          <span class="text-[var(--td-text-color-secondary)]">
            {{ $t('关联任务:') }} <b class="text-[var(--td-text-color-primary)]">{{ advanceTargetTask.name }}</b>
          </span>
          <span class="font-mono text-[var(--td-text-color-secondary)]">{{ $t('原 Cron: {0}', [advanceTargetTask.cron]) }}</span>
        </div>

        <div>
          <div class="text-xs font-bold text-[var(--td-text-color-primary)] mb-1.5">{{ $t('提前提醒时间') }}</div>
          <t-radio-group v-model="advanceMinutes" variant="default-filled" @change="updateAdvanceFormPreview">
            <t-radio-button :value="5">{{ $t('提前 5 分钟') }}</t-radio-button>
            <t-radio-button :value="10">{{ $t('提前 10 分钟') }}</t-radio-button>
            <t-radio-button :value="15">{{ $t('提前 15 分钟') }}</t-radio-button>
            <t-radio-button :value="30">{{ $t('提前 30 分钟') }}</t-radio-button>
          </t-radio-group>
        </div>

        <div>
          <div class="text-xs font-bold text-[var(--td-text-color-primary)] mb-1.5">{{ $t('提醒通知样式') }}</div>
          <t-radio-group v-model="advanceTemplateType" variant="default-filled" @change="updateAdvanceFormPreview">
            <t-radio-button value="say">{{ $t('控制台标准广播 (通用)') }}</t-radio-button>
            <t-radio-button value="tellraw">{{ $t('彩色聊天框 (仅 MC Java)') }}</t-radio-button>
            <t-radio-button value="title">{{ $t('全屏大标题 (仅 MC Java)') }}</t-radio-button>
          </t-radio-group>
        </div>

        <div>
          <div class="text-xs font-bold text-[var(--td-text-color-primary)] mb-1.5">{{ $t('新任务名称') }}</div>
          <t-input v-model="advanceForm.name" :placeholder="$t('请输入任务名称')" />
        </div>

        <div>
          <div class="text-xs font-bold text-[var(--td-text-color-primary)] mb-1.5 flex items-center justify-between">
            <span>{{ $t('定时 Cron 表达式') }}</span>
            <span v-if="!advanceForm.cron" class="text-amber-500 font-normal">{{ $t('当前规则无法自动推算，请手动填写') }}</span>
          </div>
          <t-input v-model="advanceForm.cron" :placeholder="$t('例如: 0 50 3 * * ?')" />
        </div>

        <div>
          <div class="text-xs font-bold text-[var(--td-text-color-primary)] mb-1.5">{{ $t('通知执行指令') }}</div>
          <t-textarea
            v-model="advanceForm.payload"
            :autosize="{ minRows: 2, maxRows: 4 }"
            :placeholder="$t('发送给服务器控制台的提醒指令')"
          />
        </div>
      </div>
    </t-dialog>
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

.list-anim-enter-active,
.list-anim-leave-active {
  transition:
    transform 0.4s cubic-bezier(0.2, 0.8, 0.2, 1),
    opacity 0.4s;
  content-visibility: auto;
  contain-intrinsic-size: auto 150px;
}

.list-anim-enter-from,
.list-anim-leave-to {
  opacity: 0;
  transform: translateY(16px) scale(0.98);
}

.list-anim-leave-active {
  position: absolute;
  width: 100%;
}
</style>
