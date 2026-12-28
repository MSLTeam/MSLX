<script setup lang="ts">
import { t } from '@/i18n';
import { confirmNodeAction } from '@/utils/nodeDialog';
import { ref, onMounted, computed } from 'vue';
import { useUserStore } from '@/store';
import { useInstanceSettingsTarget } from '../instanceSettingsTarget';
import { MessagePlugin, type FormRules, type FormInstanceFunctions } from 'tdesign-vue-next';
import {
  TimeIcon,
  AddIcon,
  EditIcon,
  DeleteIcon,
  PlayCircleIcon,
  StopCircleIcon,
  RefreshIcon,
  CodeIcon,
  CloseIcon,
  SaveIcon,
  BookIcon,
  DownloadIcon,
  NotificationIcon,
  SearchIcon,
} from 'tdesign-icons-vue-next';

import { CronTaskItemModel } from '@/api/model/cronTasks';
import { getCronTasks, getAllCronTasks, addCronTask, updateCronTask, deleteCronTask } from '@/api/cronTasks';

import CronGenerator from './CronGenerator.vue';
import { changeUrl } from '@/router';
import { DOC_URLS } from '@/api/docs';
import { COMMON_COMMAND_PRESETS, shiftCronMinutes, generateAdvanceNoticePayload } from '@/utils/cronHelper';

const { instanceId, isCurrent } = useInstanceSettingsTarget();
const userStore = useUserStore();

// --- 状态管理 ---
const taskList = ref<CronTaskItemModel[]>([]);
const loading = ref(false);
const isCreating = ref(false); // 控制顶部创建容器显示
const isEditingId = ref<string | null>(null);
const submitLoading = ref(false);
const formRef = ref<FormInstanceFunctions | null>(null);
const showCronGen = ref(false); // Cron生成器弹窗

// --- 导入任务状态 ---
const showImportModal = ref(false);
const allTasksList = ref<CronTaskItemModel[]>([]);
const importLoading = ref(false);
const importSearch = ref('');

const filteredImportTasks = computed(() => {
  const kw = importSearch.value.trim().toLowerCase();
  if (!kw) return allTasksList.value;
  return allTasksList.value.filter(
    (t) =>
      t.name.toLowerCase().includes(kw) ||
      t.cron.toLowerCase().includes(kw) ||
      t.type.toLowerCase().includes(kw) ||
      (t.payload && t.payload.toLowerCase().includes(kw))
  );
});

// --- 提前提醒任务状态 ---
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

// 表单数据
const formData = ref({
  id: '',
  name: '',
  cron: '',
  type: 'command',
  payload: '',
  enable: true,
  runWhenOffline: true,
});

// 任务类型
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

// 校验规则
const rules: FormRules = {
  name: [{ required: true, message: t('必填'), trigger: 'blur' }],
  cron: [{ required: true, message: t('必填'), trigger: 'blur' }],
  type: [{ required: true, message: t('必选'), trigger: 'change' }],
  payload: [
    {
      validator: (val) => {
        if ((formData.value.type === 'command' || formData.value.type === 'shell') && !val)
          return { result: false, message: t('命令内容不能为空'), type: 'error' };
        return true;
      },
      trigger: 'blur',
    },
  ],
};

// --- 方法 ---

const fetchData = async () => {
  if (!isCurrent()) return;
  if (!instanceId) return;
  loading.value = true;
  try {
    const res = await getCronTasks(instanceId);
    taskList.value = res || [];
  } catch (e: any) {
    MessagePlugin.error(e.message || t('获取列表失败'));
  } finally {
    loading.value = false;
  }
};

// 开启创建模式
const handleStartCreate = () => {
  if (isCreating.value) return; // 已经打开了
  formData.value = { id: '', name: '', cron: '', type: 'command', payload: '', enable: true, runWhenOffline: true };
  isEditingId.value = null;
  isCreating.value = true;
};

// 开启编辑模式
const handleEdit = (item: CronTaskItemModel) => {
  formData.value = {
    id: item.id,
    name: item.name,
    cron: item.cron,
    type: item.type.toLowerCase(),
    payload: item.payload,
    enable: item.enable,
    runWhenOffline: item.runWhenOffline ?? true,
  };
  isEditingId.value = item.id;
  isCreating.value = true; // 打开顶部容器
  // 滚动到顶部
  window.scrollTo({ top: 0, behavior: 'smooth' });
};

// 关闭创建/编辑容器
const handleCancelCreate = () => {
  isCreating.value = false;
  isEditingId.value = null;
};

// 提交保存
const handleSubmit = async () => {
  const result = await formRef.value?.validate();
  if (result !== true || !isCurrent()) return;

  submitLoading.value = true;
  try {
    if (isEditingId.value) {
      // 更新
      await updateCronTask(
        instanceId,
        formData.value.id,
        formData.value.name,
        formData.value.cron,
        formData.value.payload,
        formData.value.type,
        formData.value.enable,
        formData.value.runWhenOffline
      );
      MessagePlugin.success(t('更新成功'));
    } else {
      // 创建
      await addCronTask(
        instanceId,
        formData.value.name,
        formData.value.cron,
        formData.value.payload,
        formData.value.type,
        formData.value.enable,
        formData.value.runWhenOffline
      );
      MessagePlugin.success(t('创建成功'));
    }
    handleCancelCreate();
    fetchData();
  } catch (e: any) {
    MessagePlugin.error(e.message || t('操作失败'));
  } finally {
    submitLoading.value = false;
  }
};

// 删除
const handleDelete = (item: CronTaskItemModel) => {
  const confirmDialog = confirmNodeAction({
    header: t('确认删除?'),
    body: t('确定删除任务 "{0}" 吗？', [item.name]),
    theme: 'danger',
    onConfirm: async () => {
      try {
        if (!isCurrent()) return;
        await deleteCronTask(item.id);
        MessagePlugin.success(t('已删除'));
        fetchData();
        confirmDialog.hide();
      } catch (e: any) {
        MessagePlugin.error(e.message);
      }
    },
    onClose: () => confirmDialog.hide(),
  });
};

// Cron生成器回调
const onCronGenerated = (cron: string) => {
  formData.value.cron = cron;
};

// --- 导入任务处理 ---
const handleOpenImport = async () => {
  showImportModal.value = true;
  importLoading.value = true;
  try {
    const res = await getAllCronTasks();
    allTasksList.value = res || [];
  } catch (e: any) {
    MessagePlugin.error(e.message || t('获取任务列表失败'));
  } finally {
    importLoading.value = false;
  }
};

const handleApplyImport = (item: CronTaskItemModel) => {
  formData.value = {
    id: '',
    name: t('{0} (副本)', [item.name]),
    cron: item.cron,
    type: item.type.toLowerCase(),
    payload: item.payload,
    enable: true,
    runWhenOffline: item.runWhenOffline ?? true,
  };
  isEditingId.value = null;
  isCreating.value = true;
  showImportModal.value = false;
  window.scrollTo({ top: 0, behavior: 'smooth' });
  MessagePlugin.success(t('已回填任务 [{0}] 的配置', [item.name]));
};

// --- 提前提醒任务处理 ---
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
  // 推算不出来就让用户自己写
  advanceForm.value.cron = shifted || '';
  advanceForm.value.payload = generateAdvanceNoticePayload(
    advanceTemplateType.value,
    advanceMinutes.value,
    advanceTargetTask.value.type,
    advanceTargetTask.value.name
  );
};

const handleConfirmCreateAdvance = async () => {
  if (!isCurrent()) return;
  if (!advanceForm.value.name || !advanceForm.value.cron) {
    MessagePlugin.warning(t('任务名称与 Cron 规则不能为空'));
    return;
  }
  if (advanceTargetTask.value && advanceForm.value.cron.trim() === advanceTargetTask.value.cron.trim()) {
    MessagePlugin.warning(t('提醒任务的触发时间不能与原任务完全一致，请修改 Cron'));
    return;
  }
  advanceLoading.value = true;
  try {
    await addCronTask(
      instanceId,
      advanceForm.value.name,
      advanceForm.value.cron,
      advanceForm.value.payload,
      'command',
      true,
      true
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

const applyCommandPreset = (presetCommand: string) => {
  formData.value.payload = presetCommand;
  MessagePlugin.success(t('已填入常用指令预设'));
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

onMounted(fetchData);
</script>

<template>
  <div class="flex min-w-0 flex-col mx-auto w-full">
    <div class="flex flex-col items-stretch gap-3 md:flex-row md:items-center justify-between mt-5 mb-4 pb-2 border-b border-dashed border-zinc-200 dark:border-zinc-700">
      <div class="flex shrink-0 items-center gap-2">
        <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
        <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0 whitespace-nowrap">{{ $t('定时计划任务') }}</h2>
      </div>

      <div v-if="!isCreating" class="flex min-w-0 flex-wrap gap-2">
        <t-button theme="default" variant="outline" class="!rounded-lg" @click="changeUrl(DOC_URLS.cron)">
          <template #icon><book-icon /></template>{{ $t('使用文档') }}
        </t-button>
        <t-button theme="default" variant="outline" class="!rounded-lg" @click="handleOpenImport">
          <template #icon><download-icon /></template>{{ $t('导入已有任务') }}
        </t-button>
        <t-button theme="primary" class="!rounded-lg shadow-sm" @click="handleStartCreate">
          <template #icon><add-icon /></template>{{ $t('创建新任务') }}
        </t-button>
      </div>
    </div>

    <transition
      enter-active-class="transition duration-300 ease-out"
      enter-from-class="transform -translate-y-2 opacity-0"
      leave-active-class="transition duration-200 ease-in"
      leave-to-class="transform -translate-y-2 opacity-0"
    >
      <div v-if="isCreating" class="mb-6 overflow-hidden bg-white dark:bg-zinc-900/40 border border-zinc-200 dark:border-zinc-800 rounded-xl shadow-sm">
        <div class="px-6 py-3 flex justify-between items-center bg-zinc-50 dark:bg-zinc-800/50 border-b border-zinc-200 dark:border-zinc-800">
          <span class="text-sm font-bold text-zinc-700 dark:text-zinc-200">{{ isEditingId ? $t('编辑任务') : $t('创建新任务') }}</span>
          <t-button size="small" variant="text" shape="square" @click="handleCancelCreate"><close-icon /></t-button>
        </div>

        <t-form ref="formRef" :data="formData" :rules="rules" label-width="0" class="p-0">
          <div v-for="(field, idx) in [
            { title: $t('任务名称'), desc: $t('给计划任务起个易识别的名字'), key: 'name' },
            { title: $t('触发规则 (Cron)'), desc: $t('支持标准 5 位 (分 时 日 月 周) 或 6 位秒级 (秒 分 时 日 月 周)'), key: 'cron' },
            { title: $t('执行操作'), desc: $t('选择触发时要执行的动作类型'), key: 'type' }
          ]" :key="idx" class="flex flex-col md:flex-row md:items-start justify-between p-5 border-b border-dashed border-zinc-100 dark:border-zinc-800 last:border-0">
            <div class="flex-1 md:max-w-[40%] pr-0 md:pr-8 mb-3 md:mb-0">
              <div class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ field.title }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1">{{ field.desc }}</div>
            </div>
            <div class="flex-1 md:max-w-[60%] w-full flex items-center gap-2">
              <t-input v-if="field.key === 'name'" v-model="formData.name" :placeholder="$t('请输入任务名称')" class="flex-1" />
              <template v-if="field.key === 'cron'">
                <t-input v-model="formData.cron" :placeholder="$t('例如: 0 0 12 * * ?')" class="flex-1" />
                <t-button variant="outline" class="shrink-0" @click="showCronGen = true">{{ $t('生成器') }}</t-button>
              </template>
              <t-select v-if="field.key === 'type'" v-model="formData.type" :options="taskTypeOptions" class="w-full" />
            </div>
          </div>

          <div v-if="formData.type === 'command' || formData.type === 'restart' || formData.type === 'shell'" class="flex flex-col md:flex-row md:items-start justify-between p-5 border-b border-dashed border-zinc-100 dark:border-zinc-800">
            <div class="flex-1 md:max-w-[40%] pr-0 md:pr-8 mb-3 md:mb-0">
              <div class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ formData.type === 'restart' ? $t('重启提示语') : (formData.type === 'shell' ? $t('Shell 命令') : $t('控制台命令')) }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1">
                {{ formData.type === 'restart' ? $t('重启前发送给玩家的消息（系统将在重启前60秒自动广播预警并倒计时）') : (formData.type === 'shell' ? $t('输入要执行的宿主机 Shell 命令') : $t('直接输入内容，不需要加 /')) }}
              </div>
            </div>
            <div class="flex-1 md:max-w-[60%] w-full flex flex-col gap-2">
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
              <t-textarea v-model="formData.payload" :autosize="{ minRows: 2, maxRows: 4 }" :placeholder="$t('请输入内容...')" class="w-full" />
            </div>
          </div>

          <div class="flex items-center justify-between p-5">
            <div class="flex-1 pr-8">
              <div class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('启用状态') }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1">{{ $t('暂时禁用此任务而不删除它') }}</div>
            </div>
            <t-switch v-model="formData.enable" />
          </div>

          <div v-if="formData.type === 'shell'" class="flex items-center justify-between p-5 border-t border-dashed border-zinc-100 dark:border-zinc-800">
            <div class="flex-1 pr-8">
              <div class="text-sm font-bold text-[var(--td-text-color-primary)]">{{ $t('离线执行') }}</div>
              <div class="text-xs text-[var(--td-text-color-secondary)] mt-1">{{ $t('实例未运行时，也会执行该命令') }}</div>
            </div>
            <t-switch v-model="formData.runWhenOffline" />
          </div>

          <div class="px-5 py-4 bg-zinc-50/50 dark:bg-zinc-800/20 flex gap-3">
            <t-button theme="primary" :loading="submitLoading" class="!rounded-lg" @click="handleSubmit">
              <template #icon><save-icon /></template>{{ isEditingId ? $t('保存修改') : $t('立即创建') }}
            </t-button>
            <t-button theme="default" variant="base" class="!rounded-lg" @click="handleCancelCreate">{{ $t('取消') }}</t-button>
          </div>
        </t-form>
      </div>
    </transition>

    <t-loading :loading="loading" show-overlay>
      <div class="flex flex-col gap-5 mt-4">
        <div v-if="taskList.length === 0 && !loading" class="flex flex-col items-center justify-center p-12 border-2 border-dashed border-zinc-200 dark:border-zinc-800 rounded-2xl text-[var(--td-text-color-secondary)]">
          <span class="text-sm font-medium">{{ $t('暂无任务，请点击上方创建') }}</span>
        </div>

        <div v-for="item in taskList" :key="item.id" class="group flex flex-col md:flex-row items-center justify-between p-5 bg-white dark:bg-zinc-900/40 border border-zinc-200 dark:border-zinc-800 rounded-xl transition-all duration-200 hover:border-[var(--color-primary)] hover:shadow-md">
          <div class="flex-1 min-w-0 w-full">
            <div class="flex items-center gap-3 mb-3">
              <t-tag size="small" :theme="item.enable ? 'success' : 'warning'" variant="light-outline" class="!rounded-md">
                {{ item.enable ? $t('运行中') : $t('已暂停') }}
              </t-tag>
              <span class="text-base font-bold text-[var(--td-text-color-primary)] truncate">{{ item.name }}</span>
            </div>

            <div class="flex flex-wrap items-center gap-3 text-xs">
              <t-tag size="small" variant="outline" :theme="getColorByType(item.type)" class="!rounded-md uppercase font-mono">
                <template #icon><component :is="getIconByType(item.type)" /></template>
                {{ item.type }}
              </t-tag>

              <div class="flex items-center gap-1.5 px-2 py-1 bg-zinc-100 dark:bg-zinc-800 text-[var(--td-text-color-secondary)] rounded-md font-mono">
                <time-icon class="text-sm" /> {{ item.cron }}
              </div>
            </div>

            <div v-if="item.payload" class="mt-3 text-xs text-[var(--td-text-color-secondary)] bg-zinc-50 dark:bg-zinc-800/30 p-2 rounded-md border border-zinc-100 dark:border-zinc-800/50 truncate" :title="item.payload">
              {{ item.payload }}
            </div>
          </div>

          <div class="flex shrink-0 gap-1 mt-4 md:mt-0 pt-3 md:pt-0 border-t md:border-t-0 border-zinc-100 dark:border-zinc-800 w-full md:w-auto justify-end">
            <t-button
              v-if="['stop', 'restart'].includes(item.type.toLowerCase())"
              variant="text"
              theme="primary"
              class="!rounded-lg hover:!bg-[var(--color-primary)]/10"
              @click="handleOpenAdvance(item)"
            >
              <template #icon><notification-icon /></template> {{ $t('提前提醒') }}
            </t-button>
            <t-button variant="text" theme="primary" class="!rounded-lg hover:!bg-[var(--color-primary)]/10" @click="handleEdit(item)">
              <template #icon><edit-icon /></template> {{ $t('编辑') }}
            </t-button>
            <t-button variant="text" theme="danger" class="!rounded-lg hover:!bg-red-500/10" @click="handleDelete(item)">
              <template #icon><delete-icon /></template> {{ $t('删除') }}
            </t-button>
          </div>
        </div>
      </div>
    </t-loading>

    <cron-generator v-model:visible="showCronGen" :initial-value="formData.cron" @confirm="onCronGenerated" />

    <!-- 导入已有任务弹窗 -->
    <t-dialog
      v-model:visible="showImportModal"
      :header="$t('导入已有任务配置')"
      width="700px"
      :footer="false"
      placement="center"
      attach="body"
    >
      <div class="flex flex-col gap-4 mt-2">
        <t-input
          v-model="importSearch"
          :placeholder="$t('搜索任务名称、类型或 Cron 规则...')"
          clearable
        >
          <template #prefix-icon><search-icon /></template>
        </t-input>

        <div class="max-h-[420px] overflow-y-auto pr-1">
          <t-loading :loading="importLoading" show-overlay>
            <div v-if="filteredImportTasks.length === 0 && !importLoading" class="text-center py-10 text-xs text-[var(--td-text-color-secondary)]">
              {{ $t('暂无匹配的任务配置') }}
            </div>
            <div v-else class="flex flex-col py-1">
              <div
                v-for="task in filteredImportTasks"
                :key="task.id"
                class="flex items-center justify-between p-4 mb-3 last:mb-0 bg-zinc-50 dark:bg-zinc-800/40 rounded-xl border border-[var(--td-component-border)] hover:border-[var(--color-primary)]/50 transition-all shadow-xs"
              >
                <div class="flex flex-col gap-1 min-w-0 pr-4">
                  <div class="flex items-center gap-2">
                    <span class="font-bold text-sm text-[var(--td-text-color-primary)] truncate">{{ task.name }}</span>
                    <t-tag size="small" variant="light" :theme="getColorByType(task.type)" class="!rounded uppercase text-xs">
                      {{ task.type }}
                    </t-tag>
                    <t-tag size="small" theme="default" variant="light" class="!rounded text-xs">
                      {{ $t('实例 ID: {0}', [task.instanceId]) }}
                    </t-tag>
                  </div>
                  <div class="flex items-center gap-2 text-xs text-[var(--td-text-color-secondary)] font-mono">
                    <span>Cron: {{ task.cron }}</span>
                    <span v-if="task.payload" class="truncate max-w-[260px] text-zinc-400">| {{ task.payload }}</span>
                  </div>
                </div>
                <t-button theme="primary" variant="outline" size="small" class="!rounded-lg shrink-0" @click="handleApplyImport(task)">
                  {{ $t('导入') }}
                </t-button>
              </div>
            </div>
          </t-loading>
        </div>
      </div>
    </t-dialog>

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
        <div class="p-3 bg-zinc-50 dark:bg-zinc-800/50 rounded-xl border border-[var(--td-component-border)] flex items-center justify-between text-xs">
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
          <t-textarea v-model="advanceForm.payload" :autosize="{ minRows: 2, maxRows: 4 }" :placeholder="$t('发送给服务器控制台的提醒指令')" />
        </div>
      </div>
    </t-dialog>
  </div>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";
</style>
