<script setup lang="ts">
import { t } from '@/i18n';
import { ref, computed, onMounted } from 'vue';
import { useInstanceSettingsTarget } from '../instanceSettingsTarget';
import { MessagePlugin } from 'tdesign-vue-next';
import { SaveIcon, RefreshIcon } from 'tdesign-icons-vue-next';

import { getFileContent, saveFileContent } from '@/api/files';
import { getInstanceSettings } from '@/api/instance';
import { SERVER_PROPERTIES_SCHEMA, type PropertySchema } from './metadatas/serverPropertiesMeta';

const { instanceId, isCurrent, nodeId } = useInstanceSettingsTarget();
// --- 状态定义 ---
const loading = ref(false);
const saving = ref(false);
const propertiesMap = ref<Record<string, string>>({});
const rawFileContent = ref('');
const serverPropertiesPath = ref('server.properties');
const fileMissing = ref(false);

const normalizeServerPropertiesPath = (value?: string) => {
  const normalized = (value || 'server.properties').trim().replace(/\\/g, '/');
  if (!normalized) return 'server.properties';
  return normalized.replace(/\/+/g, '/').replace(/^\.\//, '');
};

// --- 文件解析 ---
const parseProperties = (content: string) => {
  const map: Record<string, string> = {};
  const lines = content.split('\n');

  lines.forEach((line) => {
    const trimmed = line.trim();
    if (!trimmed || trimmed.startsWith('#')) return; // 跳过注释和空行

    const splitIndex = trimmed.indexOf('=');
    if (splitIndex !== -1) {
      const key = trimmed.substring(0, splitIndex).trim();
      const value = trimmed.substring(splitIndex + 1).trim();
      map[key] = value;
    }
  });

  return map;
};

// 将 Map > server.properties 字符串
const stringifyProperties = (map: Record<string, string>) => {
  let content = `#Minecraft server properties\n#${new Date().toString()}\n`;

  // 按metadata排序
  const definedKeys = SERVER_PROPERTIES_SCHEMA.map((s) => s.key);
  const mapKeys = Object.keys(map);

  definedKeys.forEach((key) => {
    if (Object.prototype.hasOwnProperty.call(map, key)) {
      content += `${key}=${map[key]}\n`;
    }
  });

  // 未知的
  mapKeys.forEach((key) => {
    if (!definedKeys.includes(key)) {
      content += `${key}=${map[key]}\n`;
    }
  });

  return content;
};

// --- 数据获取与保存 ---

const loadServerPropertiesPath = async () => {
  const settings = await getInstanceSettings(instanceId, nodeId);
  serverPropertiesPath.value = normalizeServerPropertiesPath(settings.serverPropertiesPath);
};

const loadData = async () => {
  if (!isCurrent()) return;
  loading.value = true;
  fileMissing.value = false;
  try {
    await loadServerPropertiesPath();
    if (!isCurrent()) return;
    const res = await getFileContent(instanceId, serverPropertiesPath.value);
    if (res) {
      rawFileContent.value = res;
      propertiesMap.value = parseProperties(res);
      //MessagePlugin.success('配置加载成功');
    }
  } catch (e: any) {
    console.error(`读取配置文件失败: ${e.message}`);
    rawFileContent.value = '';
    propertiesMap.value = {};
    fileMissing.value = true;
    //MessagePlugin.error(`读取配置文件失败: ${e.message}`);
  } finally {
    loading.value = false;
  }
};

const handleSave = async () => {
  if (!isCurrent()) return;
  saving.value = true;
  try {
    const content = stringifyProperties(propertiesMap.value);
    await saveFileContent(instanceId, serverPropertiesPath.value, content);
    MessagePlugin.success(t('配置文件已保存'));
    // 重新加载
    loadData();
  } catch (e: any) {
    MessagePlugin.error(t('保存失败: {0}', [e.message]));
  } finally {
    saving.value = false;
  }
};

// --- 计算属性：构建渲染列表 ---

interface RenderItem extends PropertySchema {
  isUnknown?: boolean;
}

const renderList = computed<RenderItem[]>(() => {
  const list: RenderItem[] = [];
  const map = propertiesMap.value;
  const fileKeys = new Set(Object.keys(map));

  // 查询匹配项
  SERVER_PROPERTIES_SCHEMA.forEach((item) => {
    if (fileKeys.has(item.key)) {
      list.push(item);
      fileKeys.delete(item.key); // 标记已处理
    }
  });

  // 未知的
  fileKeys.forEach((key) => {
    list.push({
      key: key,
      label: key,
      desc: t('未收录的配置项'),
      type: detectType(map[key]), // 自动推断类型
      isUnknown: true,
    });
  });

  return list;
});

// 类型推断，用于未知 Key
const detectType = (val: string): 'boolean' | 'number' | 'string' => {
  if (val === 'true' || val === 'false') return 'boolean';
  if (!isNaN(Number(val)) && val !== '') return 'number';
  return 'string';
};

// --- 值的转换逻辑 (String <-> Type) ---

const getBindValue = (key: string, type: string) => {
  const val = propertiesMap.value[key];
  if (val === undefined) return type === 'boolean' ? false : ''; // 默认值

  if (type === 'boolean') {
    return val === 'true';
  }
  if (type === 'number') {
    return Number(val);
  }
  return val;
};

const setBindValue = (key: string, value: any, type: string) => {
  if (type === 'boolean') {
    propertiesMap.value[key] = String(value);
  } else {
    propertiesMap.value[key] = String(value);
  }
};

// --- 生命周期 ---

onMounted(loadData);
</script>

<template>
  <div class="flex flex-col mx-auto w-full relative pb-8">
    <div
      class="flex flex-col sm:flex-row sm:items-center justify-between gap-4 mt-5 mb-6 pb-2 border-b border-dashed border-zinc-200/60 dark:border-zinc-700/60"
    >
      <div>
        <div class="flex items-center gap-2">
          <div class="w-1 h-4 bg-[var(--color-primary)] rounded-full"></div>
          <h2 class="text-base font-bold text-[var(--td-text-color-primary)] m-0">{{ $t('Server.properties 配置编辑器') }}</h2>
        </div>
        <div class="text-xs text-[var(--td-text-color-secondary)] font-mono mt-1 pl-3">
          {{ serverPropertiesPath }}
        </div>
      </div>

      <t-space size="small" class="w-full sm:w-auto justify-end">
        <t-button
          variant="outline"
          class="!rounded-lg !bg-zinc-50 dark:!bg-zinc-800/50 !border-zinc-200 dark:!border-zinc-700 hover:!bg-zinc-100 dark:hover:!bg-zinc-800 !text-zinc-600 dark:!text-zinc-300 transition-colors"
          :loading="loading"
          @click="loadData"
        >
          <template #icon><refresh-icon /></template> {{ $t('刷新') }}
        </t-button>
        <t-button theme="primary" class="!rounded-lg shadow-sm" :loading="saving" @click="handleSave">
          <template #icon><save-icon /></template> {{ $t('保存配置') }}
        </t-button>
      </t-space>
    </div>

    <t-loading :loading="loading" :text="$t('正在读取配置文件...')">
      <t-alert
        v-if="fileMissing"
        theme="warning"
        class="!mb-4 !rounded-lg"
        :message="$t('未找到当前配置的 server.properties 文件，保存后会在该路径创建文件。')"
      />
      <div
        class="bg-white/80 dark:bg-zinc-900/40 border border-zinc-200/60 dark:border-zinc-800 rounded-xl shadow-sm backdrop-blur-md overflow-hidden"
      >
        <div
          v-if="!loading && renderList.length === 0"
          class="py-16 flex items-center justify-center text-sm font-medium text-[var(--td-text-color-secondary)]"
        >
          {{ $t('无法找到配置项或文件为空') }}
        </div>

        <div class="flex flex-col divide-y divide-dashed divide-zinc-200/60 dark:divide-zinc-700/60">
          <div
            v-for="item in renderList"
            :key="item.key"
            class="flex flex-col md:flex-row md:items-start justify-between p-5 transition-colors hover:bg-zinc-50/50 dark:hover:bg-zinc-800/20"
          >
            <div class="flex-1 md:max-w-[40%] pr-0 md:pr-8 mb-3 md:mb-0">
              <div
                class="text-sm font-bold mb-1"
                :class="item.isUnknown ? 'text-amber-600 dark:text-amber-500' : 'text-[var(--td-text-color-primary)]'"
              >
                {{ item.label }}
              </div>

              <div class="flex items-center mb-1.5" v-if="!item.isUnknown">
                <span
                  class="font-mono text-[11px] text-[var(--td-text-color-secondary)] bg-zinc-100 dark:bg-zinc-800/80 px-1.5 py-0.5 rounded tracking-wider shadow-inner"
                  >{{ item.key }}</span
                >
              </div>

              <div v-if="!item.isUnknown" class="text-xs text-[var(--td-text-color-secondary)] leading-relaxed">
                {{ item.desc || $t('暂无描述') }}
              </div>
            </div>

            <div class="flex-1 md:max-w-[60%] w-full flex md:justify-end items-center">
              <template v-if="item.type === 'boolean'">
                <t-switch
                  :model-value="getBindValue(item.key, 'boolean') as boolean"
                  @update:model-value="(v) => setBindValue(item.key, v, 'boolean')"
                />
              </template>

              <template v-else-if="item.type === 'select'">
                <t-select
                  :model-value="getBindValue(item.key, 'string')"
                  :options="item.options"
                  :placeholder="$t('请选择')"
                  class="w-full md:max-w-[400px]"
                  @update:model-value="(v) => setBindValue(item.key, v, 'string')"
                />
              </template>

              <template v-else-if="item.type === 'number'">
                <t-input-number
                  :model-value="getBindValue(item.key, 'number') as number"
                  theme="column"
                  class="w-full md:max-w-[400px]"
                  @update:model-value="(v) => setBindValue(item.key, v, 'number')"
                />
              </template>

              <template v-else>
                <t-input
                  :model-value="getBindValue(item.key, 'string') as string"
                  :placeholder="$t('未设置')"
                  class="w-full md:max-w-[400px]"
                  @update:model-value="(v) => setBindValue(item.key, v, 'string')"
                />
              </template>
            </div>
          </div>
        </div>
      </div>
    </t-loading>

    <div
      class="sticky bottom-1 z-50 ml-auto w-max flex items-center gap-2 p-1.5 mt-4 mb-2 border border-zinc-200/80 dark:border-zinc-800 bg-white dark:bg-zinc-900 shadow-xl shadow-black/10 dark:shadow-black/40 rounded-full transition-all hover:shadow-lg"
    >
      <t-button
        theme="default"
        variant="text"
        class="!rounded-full !px-5 text-zinc-500 hover:text-zinc-700 dark:hover:text-zinc-300 transition-colors"
        @click="loadData"
        :disabled="loading"
      >
        {{ $t('重置更改') }}
      </t-button>

      <t-button
        theme="primary"
        class="!rounded-full !px-6 shadow-md shadow-[var(--color-primary)]/30"
        :loading="saving"
        @click="handleSave"
      >
        <template #icon><save-icon /></template> {{ $t('保存配置') }}
      </t-button>
    </div>
  </div>
</template>

<style scoped lang="less">
@reference "@/style/tailwind/index.css";
</style>
