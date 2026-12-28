import { t } from '@/i18n';
import { getPageNodeId } from '@/utils/nodeTarget';
import { defineStore } from 'pinia';
import { InstanceListModel } from '@/api/model/instance';
import { ref } from 'vue';
import { getInstanceList } from '@/api/instance';
import { MessagePlugin } from 'tdesign-vue-next';

export const useInstanceListStore = defineStore('instanceList',()=> {
  let requestSequence = 0;
  let loadedNode = '';
  const instanceList = ref<InstanceListModel[]>([]);
  const totalInstanceCount = ref(0);
  const onlineInstanceCount = ref(0);

  async function refreshInstanceList() {
    const nodeId = getPageNodeId();
    const sequence = ++requestSequence;
    if (loadedNode !== nodeId) instanceList.value = [];
    loadedNode = nodeId;
    try{
      const result = await getInstanceList();
      if (getPageNodeId() !== nodeId || sequence !== requestSequence) return;
      instanceList.value = result;
      totalInstanceCount.value = instanceList.value.length;
      onlineInstanceCount.value = instanceList.value.filter(item=>item.status).length;
    }catch (e){
      MessagePlugin.error(t('获取实例列表失败: {0}', [e.message]));
    }

  }

  return {
    instanceList,
    refreshInstanceList,
    totalInstanceCount,
    onlineInstanceCount
  }
});

