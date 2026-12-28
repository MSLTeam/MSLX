<template>
  <l-side-nav
    v-if="settingStore.showSidebar"
    :show-logo="settingStore.showSidebarLogo"
    :layout="settingStore.layout"
    :is-fixed="settingStore.isSidebarFixed"
    :menu="sideMenu"
    :theme="settingStore.displayMode"
    :is-compact="settingStore.isSidebarCompact"
  />
</template>

<script setup lang="ts">
import { computed } from 'vue';
import { useRoute } from 'vue-router';
import { storeToRefs } from 'pinia';
import { usePermissionStore, useSettingStore } from '@/store';
import LSideNav from './SideNav.vue';

const route = useRoute();
const permissionStore = usePermissionStore();
const settingStore = useSettingStore();
const { routers: menuRouters } = storeToRefs(permissionStore);

const sideMenu = computed(() => {
  const { layout, splitMenu } = settingStore;
  let newMenuRouters = menuRouters.value;
  if (layout === 'mix' && splitMenu) {
    newMenuRouters.forEach((menu) => {
      const matchedChild = menu.children?.some(
        (subMenu) => subMenu.path.startsWith('/') && (route.path === subMenu.path || route.path.startsWith(`${subMenu.path}/`)),
      );
      if (route.path.indexOf(menu.path) === 0 || matchedChild) {
        newMenuRouters = menu.children.map((subMenu) => ({
          ...subMenu,
          path: subMenu.path.startsWith('/') ? subMenu.path : `${menu.path}/${subMenu.path}`,
        }));
      }
    });
  }
  return newMenuRouters as any;
});
</script>
