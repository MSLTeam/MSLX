import { t } from '@/i18n';
import Layout from '@/layouts/index.vue';

const IFrame = () => import('@/layouts/components/FrameBlank.vue');

export default [
  {
    path: '/frame',
    name: 'Frame',
    component: Layout,
    redirect: '/frame/doc',
    meta: {
      icon: 'earth',
      title: t('链接'),
      roleCode: ['admin', 'user']
    },

    children: [
      {
        path: 'MSLX',
        name: 'MSLX',
        component: IFrame,
        meta: {
          frameSrc: 'https://mslx.mslmc.cn',
          frameBlank: true,
          title: t('MSLX 文档'),
          icon: 'book',
          roleCode: ['admin', 'user']
        },
      },
      {
        path: 'MSLUser',
        name: 'MSLUser',
        component: IFrame,
        meta: {
          frameSrc: 'https://user.mslmc.net',
          frameBlank: true,
          title: t('MSL 用户中心'),
          icon: 'user-arrow-left',
          roleCode: ['admin', 'user']
        },
      },
    ],
  },
];
