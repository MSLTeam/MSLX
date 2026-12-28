import { t } from '@/i18n';
import Layout from '@/layouts/index.vue';

export default [
  {
    path: '/users',
    component: Layout,
    name: 'usersBase',
    meta: {
      title: t('用户管理'),
      icon: 'user',
    },
    children: [
      {
        path: '',
        name: 'users',
        component: () => import('@/pages/users/index.vue'),
        meta: { title: t('用户管理'), hidden: true },
      },
    ],
  },
  {
    path: '/settings',
    component: Layout,
    name: 'settingsBase',
    meta: {
      title: t('设置'),
      icon: 'setting',
      roleCode: ['admin', 'user'],
    },
    children: [
      {
        path: 'profile',
        name: 'settings',
        component: () => import('@/pages/settings/base/index.vue'),
        meta: { title: t('基础设置'), icon: 'user-setting', roleCode: ['admin', 'user'] },
      },
      {
        path: 'daemon',
        name: 'daemonSettings',
        component: () => import('@/pages/settings/daemon/index.vue'),
        meta: { title: t('系统设置'), icon: 'system-setting', roleCode: ['admin'] },
      },
      {
        path: 'plugins',
        name: 'plugins',
        component: () => import('@/pages/plugins/pluginsManager/index.vue'),
        meta: { title: t('插件管理'), icon: 'terminal', roleCode: ['admin'] },
      },
      {
        path: 'nodes',
        name: 'nodes',
        component: () => import('@/pages/settings/nodeManagement/index.vue'),
        meta: { title: t('节点管理'), icon: 'server', roleCode: ['admin'] },
      },
      {
        path: 'docker',
        name: 'dockerImages',
        component: () => import('@/pages/settings/docker/index.vue'),
        meta: { title: t('Docker 镜像'), icon: 'layers', roleCode: ['admin'] },
      },
    ],
  },
  {
    path: '/about',
    component: Layout,
    name: 'aboutBase',
    meta: {
      title: t('关于面板'),
      icon: 'info-circle',
      roleCode: ['admin', 'user'],
    },
    children: [
      {
        path: '',
        name: 'about',
        component: () => import('@/pages/about/index.vue'),
        meta: { title: t('关于面板'), hidden: true, roleCode: ['admin', 'user'] },
      },
    ],
  },
];
