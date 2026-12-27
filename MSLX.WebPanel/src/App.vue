<script setup lang="ts">
import { computed, onMounted, onUnmounted, watch } from 'vue';
import enUS from 'tdesign-vue-next/es/locale/en_US';
import zhCN from 'tdesign-vue-next/es/locale/zh_CN';
import zhTW from 'tdesign-vue-next/es/locale/zh_TW';
import { locale } from '@/i18n';
import { useSettingStore, useUpdateStore, useNodeStore, useWebpanelStore } from '@/store';
import UpdateModal from '@/components/UpdateModal.vue';

const store = useSettingStore();
const componentPacks = { 'zh-CN': zhCN, 'zh-TW': zhTW, 'en-US': enUS };
const pack = componentPacks[locale as keyof typeof componentPacks] ?? zhCN;
const { months, weekdays, quarters } = pack.datePicker;
const componentLocale = {
  ...pack,
  datePicker: { ...pack.datePicker, months: [...months], weekdays: [...weekdays], quarters: [...quarters] },
  rate: { ...pack.rate, rateText: [...pack.rate.rateText] },
};
const updateStore = useUpdateStore();
const nodeStore = useNodeStore();
const webpanelStore = useWebpanelStore();
watch(() => nodeStore.activeNodeId, () => { updateStore.showUpdateModal = false; });

const mode = computed(() => store.displayMode);

// 监听主题变化的对象
const mediaQuery = window.matchMedia('(prefers-color-scheme: dark)');

// handle变更主题
const handleSystemChange = (e: MediaQueryListEvent) => {
  store.setSystemTheme(e.matches ? 'dark' : 'light');
};

onMounted(() => {
  updateStore.checkAppUpdate(false);

  // 挂载监听
  mediaQuery.addEventListener('change', handleSystemChange);

  // 初始化校准
  store.setSystemTheme(mediaQuery.matches ? 'dark' : 'light');
  if (!store.isThemeCustomized && webpanelStore.settings.webPanelDefaultThemeMode) {
    store.applyDefaultTheme(webpanelStore.settings);
  }
  store.changeMode(store.mode as 'dark' | 'light' | 'auto');
});

onUnmounted(() => {
  mediaQuery.removeEventListener('change', handleSystemChange);
});
</script>

<template>
  <t-config-provider :global-config="componentLocale">
    <router-view :class="[mode]" />
    <update-modal
      :visible="updateStore.showUpdateModal"
      :target-node-id="updateStore.targetNodeId"
      :target-node-name="updateStore.targetNodeId === 'local' ? $t('主节点') : nodeStore.slaveNodes.find(n => n.nodeId === updateStore.targetNodeId)?.nodeName"
      :update-info="updateStore.updateInfo"
      :download-info="updateStore.downloadInfo"
      @close="updateStore.showUpdateModal = false"
      @skip="updateStore.handleSkipVersion"
    />
  </t-config-provider>
</template>

<style lang="less" scoped>
#nprogress .bar {
  background: var(--td-brand-color) !important;
}
</style>
