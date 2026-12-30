<script setup lang="ts">
import { t } from '@/i18n';
import { Tag as TTag, Icon as TIcon, Tooltip as TTooltip } from 'tdesign-vue-next';
import { useUserStore } from '@/store';
import pkg from '@/../package.json';
import { useInstanceListStore } from '@/store/modules/instance';
import { onMounted, ref } from 'vue';
import { getPageNodeId } from '@/utils/nodeTarget';
import { getDaemonStatusInfo } from '@/api/update';
import { changeUrl } from '@/router';
const userStore = useUserStore();
const instanceListStore = useInstanceListStore();
const targetNodeId = getPageNodeId();
const nodeInfo = ref(userStore.userInfo);
const loading = ref(true);
const loadError = ref('');

onMounted(async () => {
  try {
    await Promise.all([
      instanceListStore.refreshInstanceList(),
      targetNodeId === 'local' ? Promise.resolve() : getDaemonStatusInfo(targetNodeId).then(info => { nodeInfo.value = info; }),
    ]);
  } catch (error: any) { loadError.value = t('目标节点信息加载失败: {0}', [error.message]); }
  finally { loading.value = false; }
});
</script>

<template>
  <t-loading v-if="loading" :text="$t('正在读取节点信息')" />
  <t-alert v-else-if="loadError" theme="error" :message="loadError" />
  <div v-else
    class="design-card w-full bg-white dark:bg-zinc-800 p-5 sm:p-6 rounded-2xl border border-[var(--td-component-border)] shadow-sm transition-all duration-300"
  >
    <div class="grid grid-cols-[repeat(auto-fill,minmax(260px,1fr))] gap-4">
      <div
        class="flex items-center justify-between p-3.5 rounded-xl bg-zinc-50/50 dark:bg-zinc-900/30 border border-zinc-200/80 dark:border-zinc-700/60 hover:border-zinc-300 dark:hover:border-zinc-500 hover:bg-zinc-100/50 dark:hover:bg-zinc-800/40 transition-all group cursor-pointer"
        @click="changeUrl('/instance/list')"
        @auxclick.middle.prevent="changeUrl('/instance/list', true)"
      >
        <span class="flex items-center gap-2 text-[var(--td-text-color-secondary)] shrink-0 text-sm">
          <t-icon
            name="server"
            class="text-[var(--td-text-color-secondary)] group-hover:text-[var(--color-primary)] transition-colors duration-300"
          />
          <span>{{ $t('在线实例：') }}</span>
        </span>
        <span class="text-[var(--td-text-color-primary)] font-semibold text-sm text-right break-all pl-2">
          {{ instanceListStore.onlineInstanceCount }} / {{ instanceListStore.totalInstanceCount }}
        </span>
      </div>

      <div
        class="flex items-center justify-between p-3.5 rounded-xl bg-zinc-50/50 dark:bg-zinc-900/30 border border-zinc-200/80 dark:border-zinc-700/60 hover:border-zinc-300 dark:hover:border-zinc-500 hover:bg-zinc-100/50 dark:hover:bg-zinc-800/40 transition-all group"
      >
        <span class="flex items-center gap-2 text-[var(--td-text-color-secondary)] shrink-0 text-sm">
          <t-icon
            name="logo-codepen"
            class="text-[var(--td-text-color-secondary)] group-hover:text-[var(--color-primary)] transition-colors duration-300"
          />
          <span>{{ $t('NET环境：') }}</span>
        </span>
        <span class="text-[var(--td-text-color-primary)] font-semibold text-sm text-right break-all pl-2">
          {{ nodeInfo.systemInfo.netVersion }}
        </span>
      </div>

      <div
        class="flex items-center justify-between p-3.5 rounded-xl bg-zinc-50/50 dark:bg-zinc-900/30 border border-zinc-200/80 dark:border-zinc-700/60 hover:border-zinc-300 dark:hover:border-zinc-500 hover:bg-zinc-100/50 dark:hover:bg-zinc-800/40 transition-all group"
      >
        <span class="flex items-center gap-2 text-[var(--td-text-color-secondary)] shrink-0 text-sm">
          <t-icon
            name="dashboard"
            class="text-[var(--td-text-color-secondary)] group-hover:text-[var(--color-primary)] transition-colors duration-300"
          />
          <span>{{ $t('面板版本：') }}</span>
        </span>
        <t-tooltip :content="pkg.version" max-width="400px">
          <span class="text-[var(--td-text-color-primary)] font-semibold text-sm text-right truncate min-w-0 pl-2">
            v{{ pkg.version }}
          </span>
        </t-tooltip>
      </div>

      <div
        class="flex items-center justify-between p-3.5 rounded-xl bg-zinc-50/50 dark:bg-zinc-900/30 border border-zinc-200/80 dark:border-zinc-700/60 hover:border-zinc-300 dark:hover:border-zinc-500 hover:bg-zinc-100/50 dark:hover:bg-zinc-800/40 transition-all group"
      >
        <span class="flex items-center gap-2 text-[var(--td-text-color-secondary)] shrink-0 text-sm">
          <t-icon
            name="cloud"
            class="text-[var(--td-text-color-secondary)] group-hover:text-[var(--color-primary)] transition-colors duration-300"
          />
          <span>{{ $t('节点版本：') }}</span>
        </span>
        <t-tooltip :content="`v${nodeInfo.version}`" max-width="400px">
          <span class="text-[var(--td-text-color-primary)] font-semibold text-sm text-right truncate min-w-0 pl-2">
            v{{ nodeInfo.version }}
          </span>
        </t-tooltip>
      </div>

      <div
        class="flex items-center justify-between p-3.5 rounded-xl bg-zinc-50/50 dark:bg-zinc-900/30 border border-zinc-200/80 dark:border-zinc-700/60 hover:border-zinc-300 dark:hover:border-zinc-500 hover:bg-zinc-100/50 dark:hover:bg-zinc-800/40 transition-all group"
      >
        <span class="flex items-center gap-2 text-[var(--td-text-color-secondary)] shrink-0 text-sm">
          <t-icon
            name="desktop"
            class="text-[var(--td-text-color-secondary)] group-hover:text-[var(--color-primary)] transition-colors duration-300"
          />
          <span>{{ $t('主机名：') }}</span>
        </span>
        <span class="text-[var(--td-text-color-primary)] font-semibold text-sm text-right truncate min-w-0 pl-2">
          {{ nodeInfo.systemInfo.hostname }}
        </span>
      </div>

      <div
        class="flex items-center justify-between p-3.5 rounded-xl bg-zinc-50/50 dark:bg-zinc-900/30 border border-zinc-200/80 dark:border-zinc-700/60 hover:border-zinc-300 dark:hover:border-zinc-500 hover:bg-zinc-100/50 dark:hover:bg-zinc-800/40 transition-all group"
      >
        <span class="flex items-center gap-2 text-[var(--td-text-color-secondary)] shrink-0 text-sm">
          <t-icon
            name="system-code"
            class="text-[var(--td-text-color-secondary)] group-hover:text-[var(--color-primary)] transition-colors duration-300"
          />
          <span>{{ $t('系统类型：') }}</span>
        </span>
        <span class="text-[var(--td-text-color-primary)] font-semibold text-sm text-right break-all pl-2">
          {{ nodeInfo.systemInfo.osType }} ({{ nodeInfo.systemInfo.osArchitecture }})
        </span>
      </div>

      <div
        class="flex items-center justify-between p-3.5 rounded-xl bg-zinc-50/50 dark:bg-zinc-900/30 border border-zinc-200/80 dark:border-zinc-700/60 hover:border-zinc-300 dark:hover:border-zinc-500 hover:bg-zinc-100/50 dark:hover:bg-zinc-800/40 transition-all group"
      >
        <span class="flex items-center gap-2 text-[var(--td-text-color-secondary)] shrink-0 text-sm">
          <t-icon
            name="system-setting"
            class="text-[var(--td-text-color-secondary)] group-hover:text-[var(--color-primary)] transition-colors duration-300"
          />
          <span>{{ $t('系统版本：') }}</span>
        </span>
        <t-tooltip :content="nodeInfo.systemInfo.osVersion" max-width="400px">
          <span class="text-[var(--td-text-color-primary)] font-semibold text-sm text-right truncate min-w-0 pl-2">
            {{ nodeInfo.systemInfo.osVersion }}
          </span>
        </t-tooltip>
      </div>

      <div
        class="flex items-center justify-between p-3.5 rounded-xl bg-zinc-50/50 dark:bg-zinc-900/30 border border-zinc-200/80 dark:border-zinc-700/60 hover:border-zinc-300 dark:hover:border-zinc-500 hover:bg-zinc-100/50 dark:hover:bg-zinc-800/40 transition-all group"
      >
        <span class="flex items-center gap-2 text-[var(--td-text-color-secondary)] shrink-0 text-sm">
          <t-icon
            name="check-circle"
            class="text-[var(--td-text-color-secondary)] group-hover:text-[var(--color-primary)] transition-colors duration-300"
          />
          <span>{{ $t('版本匹配：') }}</span>
        </span>
        <span class="flex justify-end pl-2">
          <t-tag
            :theme="pkg.version.startsWith(nodeInfo.targetFrontendVersion.panel) ? 'success' : 'danger'"
            shape="round"
          >
            {{ pkg.version.startsWith(nodeInfo.targetFrontendVersion.panel) ? $t('正确匹配') : $t('请更新') }}
          </t-tag>
        </span>
      </div>
    </div>
  </div>
</template>

<style scoped>
@reference "@/style/tailwind/index.css";
</style>
