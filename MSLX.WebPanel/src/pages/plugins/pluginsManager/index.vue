<script setup lang="ts">
import { t } from '@/i18n';
import { getPageNodeId } from '@/utils/nodeTarget';
const targetNodeId = getPageNodeId();
import { ref } from 'vue';
import { BookFilledIcon, AppIcon, StoreIcon, RefreshIcon, SearchIcon, UploadIcon } from 'tdesign-icons-vue-next';
import { MessagePlugin } from 'tdesign-vue-next';
import { changeUrl } from '@/router';
import { DOC_URLS } from '@/api/docs';
import { postUploadLocalPlugin } from '@/api/plugins';

import InstalledPlugins from './components/InstalledPlugins.vue';
import PluginMarket from './components/PluginMarket.vue';
import FileUploader from '@/pages/instance/files/components/FileUploader.vue';
import { pluginStateChanged } from '@/utils/pluginManager';

const activeTab = ref('installed');
const searchKeyword = ref('');
const showUploadDialog = ref(false);

const installedRef = ref<InstanceType<typeof InstalledPlugins> | null>(null);
const marketRef = ref<InstanceType<typeof PluginMarket> | null>(null);

const triggerRefresh = () => {
  if (installedRef.value) installedRef.value.getList();
};

const triggerSearch = () => {
  if (marketRef.value) marketRef.value.handleSearch(searchKeyword.value);
};

const handleRefreshPage = () => {
  window.location.reload();
};

const handlePluginUpload = async (uploadId: string, task: any) => {
  await postUploadLocalPlugin(uploadId, task.file?.name || task.name, task.nodeId || targetNodeId);
};

const onUploadSuccess = () => {
  MessagePlugin.success(t('本地插件上传并热重载成功！'));
  triggerRefresh();
  pluginStateChanged.value = true;
};
</script>

<template>
  <div class="mx-auto flex flex-col gap-5 text-[var(--td-text-color-primary)] pb-5">
    <transition name="fade">
      <t-alert v-if="pluginStateChanged" theme="warning" class="!rounded-xl shadow-sm border border-yellow-500/20">
        <template #message>
          <div class="flex items-center gap-4 w-full">
            <span class="flex-1 text-sm font-medium">{{ $t('插件状态已发生更改，请刷新页面以完整应用页面元素的变更。') }}</span>
            <t-button size="small" theme="primary" variant="base" @click="handleRefreshPage">
              <template #icon><refresh-icon /></template>
              {{ $t('立即刷新') }}
            </t-button>
          </div>
        </template>
      </t-alert>
    </transition>
    <div
      class="design-card flex flex-col xl:flex-row xl:items-center justify-between gap-5 p-5 bg-[var(--td-bg-color-container)]/80 rounded-2xl border border-[var(--td-component-border)] shadow-sm text-left transition-all"
    >
      <div class="flex flex-col gap-1.5 items-start">
        <h2 class="text-lg font-bold tracking-tight text-[var(--td-text-color-primary)] m-0">{{ $t('插件管理') }}</h2>
        <div class="leading-relaxed text-sm text-[var(--td-text-color-secondary)] m-0">
          <span v-if="activeTab === 'installed'"
            >{{ $t('本地插件存放于') }}
            <code
              class="bg-blue-100/60 dark:bg-blue-800/60 px-1.5 py-0.5 rounded text-xs mx-1 font-mono font-bold text-blue-600 dark:text-blue-300"
              >DaemonData/Plugins</code
            >
            {{ $t('目录，支持热插拔与即时重载。') }}</span
          >
          <span v-else>{{ $t('浏览官方插件市场，发现更多功能，一键下载至本地安装 。') }}</span>
        </div>
      </div>

      <div class="flex items-center gap-3 flex-wrap">
        <t-radio-group
          v-model="activeTab"
          variant="default-filled"
          class="!bg-zinc-100 dark:!bg-zinc-800/60 !p-1 rounded-xl"
        >
          <t-radio-button value="installed" class="!rounded-lg">
            <div class="flex items-center gap-1 font-medium"><app-icon />{{ $t('已安装') }}</div>
          </t-radio-button>
          <t-radio-button value="market" class="!rounded-lg">
            <div class="flex items-center gap-1 font-medium"><store-icon />{{ $t('插件市场') }}</div>
          </t-radio-button>
        </t-radio-group>

        <div class="w-[1px] h-6 bg-zinc-200 dark:bg-zinc-700/60 mx-1 hidden sm:block"></div>

        <t-button v-if="activeTab === 'installed'" variant="dashed" class="!rounded-xl" @click="triggerRefresh">
          <template #icon><refresh-icon /></template>
          {{ $t('刷新列表') }}
        </t-button>

        <t-button
          v-if="activeTab === 'installed'"
          theme="primary"
          variant="base"
          class="!rounded-xl"
          @click="showUploadDialog = true"
        >
          <template #icon><upload-icon /></template>
          {{ $t('上传插件') }}
        </t-button>

        <div v-if="activeTab === 'market'" class="w-full sm:w-auto">
          <t-input
            v-model="searchKeyword"
            :placeholder="$t('搜索插件...')"
            clearable
            class="!w-full sm:!w-64"
            @enter="triggerSearch"
            @clear="triggerSearch"
          >
            <template #prefixIcon><search-icon /></template>
          </t-input>
        </div>

        <t-button theme="primary" class="!rounded-xl" @click="changeUrl(DOC_URLS.plugin_dev)">
          <template #icon><book-filled-icon /></template>
          {{ $t('开发指北') }}
        </t-button>
      </div>
    </div>

    <transition name="fade" mode="out-in">
      <keep-alive>
        <installed-plugins
          v-if="activeTab === 'installed'"
          ref="installedRef"
          @go-market="activeTab = 'market'"
          @upload-plugin="showUploadDialog = true"
        />
        <plugin-market v-else-if="activeTab === 'market'" ref="marketRef" />
      </keep-alive>
    </transition>

    <file-uploader
      v-model:visible="showUploadDialog"
      :title="$t('上传本地插件')"
      accept=".dll"
      :allow-folder="false"
      :custom-upload-handler="handlePluginUpload"
      @success="onUploadSuccess"
    />
  </div>
</template>

<style scoped>
@reference "@/style/tailwind/index.css";
.fade-enter-active,
.fade-leave-active {
  transition:
    opacity 0.2s ease,
    transform 0.2s ease;
}
.fade-enter-from,
.fade-leave-to {
  opacity: 0;
  transform: translateY(10px);
}
:deep(.t-radio-button) {
  border: none !important;
}
:deep(.t-radio-button.t-is-checked) {
  background-color: var(--td-bg-color-container) !important;
  box-shadow: 0 1px 3px rgba(0, 0, 0, 0.1);
}
</style>
