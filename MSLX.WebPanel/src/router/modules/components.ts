import { t } from '@/i18n';
import Layout from '@/layouts/index.vue';

// 这里放隐藏的页面
export default [
  {
    path: '/frp/console',
    component: Layout,
    meta: { hidden: true },
    children: [
      {
        path: ':frpId',
        name: 'FrpConsole',
        component: () => import('@/pages/frp/console/index.vue'),
        meta: {
          title: t('隧道控制台'),
          hidden: true,
          activeMenu: '/frp/list'
        },
      },
    ],
  },
  {
    path: '/instance/console',
    component: Layout,
    meta: { hidden: true },
    children: [
      {
        path: ':serverId',
        name: 'InstanceConsole',
        component: () => import('@/pages/instance/console/index.vue'),
        meta: {
          title: t('服务器控制台'),
          hidden: true,
          activeMenu: '/instance/list'
        },
      },
    ],
  },
  {
    path: '/instance/files',
    component: Layout,
    meta: { hidden: true },
    children: [
      {
        path: ':serverFilesId',
        name: 'InstanceFiles',
        component: () => import('@/pages/instance/files/index.vue'),
        meta: {
          title: t('文件管理'),
          hidden: true,
          activeMenu: '/instance/list'
        },
      },
    ],
  },
]
