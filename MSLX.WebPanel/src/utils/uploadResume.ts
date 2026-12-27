import { t } from '@/i18n';
import { blake3 } from '@noble/hashes/blake3.js';
import { computeChunkCrc32cLocal, computeFileBlake3Local, toHex } from './uploadHash';

export interface UploadFileHandleLike {
  getFile(): Promise<File>;
  queryPermission?: (descriptor?: { mode?: 'read' | 'readwrite' }) => Promise<PermissionState>;
  requestPermission?: (descriptor?: { mode?: 'read' | 'readwrite' }) => Promise<PermissionState>;
}

export interface UploadResumeRecord {
  key: string;
  uploadId: string;
  nodeId: string;
  fileName: string;
  fileSize: number;
  lastModified: number;
  chunkSize: number;
  totalChunks: number;
  fingerprint: string;
  kind?: 'package' | 'core' | 'file';
  blake3?: string;
  receivedChunks: number[];
  updatedAt: number;
  /** 用户主动取消后保留分片，但刷新时不再作为待恢复任务提示。 */
  cancelledAt?: number;
  fileHandle?: UploadFileHandleLike;
}

const DB_NAME = 'mslx-upload-resume';
const STORE_NAME = 'sessions';
const DB_VERSION = 1;
const HASH_WINDOW_SIZE = 1024 * 1024;
const UPLOAD_RESUME_TTL_MS = 2 * 60 * 60 * 1000;

function openDatabase(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    if (!('indexedDB' in window)) {
      reject(new Error(t('当前浏览器不支持 IndexedDB')));
      return;
    }

    const request = window.indexedDB.open(DB_NAME, DB_VERSION);
    request.onupgradeneeded = () => {
      const database = request.result;
      if (!database.objectStoreNames.contains(STORE_NAME)) {
        const store = database.createObjectStore(STORE_NAME, { keyPath: 'key' });
        store.createIndex('nodeId', 'nodeId', { unique: false });
        store.createIndex('updatedAt', 'updatedAt', { unique: false });
      }
    };
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error || new Error(t('打开上传恢复存储失败')));
  });
}

async function withStore<T>(
  mode: IDBTransactionMode,
  action: (store: IDBObjectStore, resolve: (value: T) => void, reject: (reason?: unknown) => void) => void,
): Promise<T> {
  const database = await openDatabase();
  return new Promise<T>((resolve, reject) => {
    const transaction = database.transaction(STORE_NAME, mode);
    const store = transaction.objectStore(STORE_NAME);
    action(store, resolve, reject);
    transaction.oncomplete = () => database.close();
    transaction.onerror = () => reject(transaction.error || new Error(t('访问上传恢复存储失败')));
    transaction.onabort = () => reject(transaction.error || new Error(t('上传恢复存储事务已取消')));
  });
}

export async function saveUploadResumeRecord(record: UploadResumeRecord): Promise<void> {
  await withStore<void>('readwrite', (store, resolve, reject) => {
    const request = store.put(record);
    request.onsuccess = () => resolve();
    request.onerror = () => reject(request.error || new Error(t('保存上传恢复记录失败')));
  });
}

export async function getUploadResumeRecords(nodeId: string): Promise<UploadResumeRecord[]> {
  return withStore<UploadResumeRecord[]>('readwrite', (store, resolve, reject) => {
    const request = store.getAll();
    request.onsuccess = () => {
      const cutoff = Date.now() - UPLOAD_RESUME_TTL_MS;
      const allRecords = request.result as UploadResumeRecord[];
      const records = allRecords
        .filter((record) => record.updatedAt >= cutoff)
        .filter((record) => record.nodeId === nodeId)
        .sort((a, b) => b.updatedAt - a.updatedAt);
      for (const record of allRecords) {
        if (record.updatedAt < cutoff) store.delete(record.key);
      }
      resolve(records);
    };
    request.onerror = () => reject(request.error || new Error(t('读取上传恢复记录失败')));
  });
}

export async function deleteUploadResumeRecord(key: string): Promise<void> {
  await withStore<void>('readwrite', (store, resolve, reject) => {
    const request = store.delete(key);
    request.onsuccess = () => resolve();
    request.onerror = () => reject(request.error || new Error(t('删除上传恢复记录失败')));
  });
}

export async function computeFastFileFingerprint(file: File): Promise<string> {
  const windowSize = Math.min(HASH_WINDOW_SIZE, file.size);
  const head = new Uint8Array(await file.slice(0, windowSize).arrayBuffer());
  const tailStart = Math.max(0, file.size - windowSize);
  const tail = new Uint8Array(await file.slice(tailStart, file.size).arrayBuffer());

  const metadata = new TextEncoder().encode(
    [file.name, file.size, file.lastModified, tailStart].join('|'),
  );
  const input = new Uint8Array(metadata.length + head.length + tail.length);
  input.set(metadata, 0);
  input.set(head, metadata.length);
  input.set(tail, metadata.length + head.length);

  return `head-tail-blake3:${file.size}:${toHex(blake3(input))}`;
}

interface ChunkCrc32cOptions {
  useWorker?: boolean;
  signal?: AbortSignal;
}

interface CrcTask {
  id: number;
  chunk: Blob;
  signal?: AbortSignal;
  abort: () => void;
  resolve: (value: string) => void;
  reject: (reason: unknown) => void;
  settled: boolean;
}

interface CrcWorkerSlot {
  worker?: Worker;
  task?: CrcTask;
}

const crcQueue: CrcTask[] = [];
const crcWorkerSlots: CrcWorkerSlot[] = [];
let nextCrcTaskId = 0;

// Worker 无法读取页面选中的语言，交由主线程翻译。
function workerError(code: string) {
  switch (code) {
    case 'missing_chunk': return new Error(t('缺少待计算的分片'));
    case 'missing_file': return new Error(t('缺少待计算的文件'));
    case 'hash_failed': return new Error(t('计算文件校验值失败'));
    default: return new Error(code);
  }
}

async function localHashResult(result: Promise<string>, signal?: AbortSignal) {
  try {
    return await result;
  } catch (error) {
    if (signal?.aborted) throw new Error(t('已取消'));
    throw error;
  }
}

function settleCrcTask(task: CrcTask, error?: unknown, result?: string, discardWorker = false) {
  if (task.settled) return;
  task.settled = true;
  task.signal?.removeEventListener('abort', task.abort);
  const queuedIndex = crcQueue.indexOf(task);
  if (queuedIndex >= 0) crcQueue.splice(queuedIndex, 1);
  const slot = crcWorkerSlots.find((candidate) => candidate.task === task);
  if (slot) {
    slot.task = undefined;
    if (discardWorker && slot.worker) {
      slot.worker.onmessage = null;
      slot.worker.onerror = null;
      slot.worker.onmessageerror = null;
      slot.worker.terminate();
      slot.worker = undefined;
    }
  }
  if (result !== undefined) task.resolve(result);
  else task.reject(error);
  // 失败、取消和同步 postMessage 异常也必须继续调度后续任务。
  queueMicrotask(runCrcQueue);
}

function runCrcQueue() {
  while (crcQueue.length > 0) {
    let slot = crcWorkerSlots.find((candidate) => !candidate.task);
    if (!slot) {
      if (crcWorkerSlots.length >= 2) return;
      slot = {};
      crcWorkerSlots.push(slot);
    }
    const currentSlot = slot;
    const task = crcQueue.shift()!;
    currentSlot.task = task;
    try {
      if (!currentSlot.worker) {
        const worker = new Worker(new URL('./blake3Worker.ts', import.meta.url), { type: 'module' });
        currentSlot.worker = worker;
        worker.onmessage = (event: MessageEvent<{ taskId?: number; crc32c?: string; error?: string }>) => {
          const activeTask = currentSlot.task;
          if (currentSlot.worker !== worker || !activeTask || event.data.taskId !== activeTask.id) return;
          if (typeof event.data.crc32c === 'string') settleCrcTask(activeTask, undefined, event.data.crc32c);
          else if (event.data.error) settleCrcTask(activeTask, workerError(event.data.error));
        };
        const fail = () => {
          if (currentSlot.worker !== worker) return;
          if (currentSlot.task) {
            settleCrcTask(currentSlot.task, new Error(t('计算分片 CRC32C 的 Worker 通信失败')), undefined, true);
          } else {
            worker.terminate();
            currentSlot.worker = undefined;
          }
        };
        worker.onerror = fail;
        worker.onmessageerror = fail;
      }
      currentSlot.worker.postMessage({ type: 'crc32c', taskId: task.id, chunk: task.chunk });
    } catch (error) {
      settleCrcTask(task, error, undefined, true);
    }
  }
}

function computeChunkCrc32cWithWorker(chunk: Blob, signal?: AbortSignal): Promise<string> {
  return new Promise((resolve, reject) => {
    const task: CrcTask = {
      id: ++nextCrcTaskId,
      chunk,
      signal,
      abort: () => settleCrcTask(task, new Error(t('已取消')), undefined, true),
      resolve,
      reject,
      settled: false,
    };
    signal?.addEventListener('abort', task.abort, { once: true });
    if (signal?.aborted) {
      task.abort();
      return;
    }
    crcQueue.push(task);
    runCrcQueue();
  });
}

/**
 * 在 Worker 中计算单个上传分片的 CRC32C，避免大分片校验占用主线程。
 */
export async function computeChunkCrc32c(chunk: Blob, options: ChunkCrc32cOptions = {}): Promise<string> {
  if (options.signal?.aborted) throw new Error(t('已取消'));
  if (options.useWorker !== false && typeof Worker !== 'undefined') {
    try {
      return await computeChunkCrc32cWithWorker(chunk, options.signal);
    } catch (error) {
      if (options.signal?.aborted) throw error;
      // Worker 创建或加载失败时保留兼容回退，避免不支持模块 Worker 的浏览器无法上传。
    }
  }
  return localHashResult(computeChunkCrc32cLocal(chunk, options.signal), options.signal);
}

/**
 * 流式计算完整文件 BLAKE3，不会把整个大文件一次性读入内存。
 */
export async function computeFileBlake3(file: File): Promise<string> {
  return computeFileBlake3WithOptions(file);
}

export interface FileBlake3Options {
  useWorker?: boolean;
  signal?: AbortSignal;
  onProgress?: (progress: number) => void;
}

function computeFileBlake3WithWorker(file: File, options: FileBlake3Options): Promise<string> {
  return new Promise((resolve, reject) => {
    let worker: Worker;
    try {
      worker = new Worker(new URL('./blake3Worker.ts', import.meta.url), { type: 'module' });
    } catch {
      localHashResult(computeFileBlake3Local(file, options.signal, options.onProgress), options.signal).then(resolve, reject);
      return;
    }

    const cleanup = () => {
      worker.terminate();
      options.signal?.removeEventListener('abort', abort);
    };
    const abort = () => {
      cleanup();
      reject(new Error(t('已取消')));
    };

    worker.onmessage = (event: MessageEvent<{ blake3?: string; progress?: number; error?: string }>) => {
      if (typeof event.data.progress === 'number') options.onProgress?.(event.data.progress);
      if (event.data.blake3) {
        cleanup();
        resolve(event.data.blake3);
      } else if (event.data.error) {
        cleanup();
        reject(workerError(event.data.error));
      }
    };
    worker.onerror = (event) => {
      cleanup();
      reject(new Error(event.message || t('计算文件校验值失败')));
    };
    options.signal?.addEventListener('abort', abort, { once: true });
    if (options.signal?.aborted) {
      abort();
      return;
    }
    worker.postMessage({ type: 'blake3', file });
  });
}

export function computeFileBlake3WithOptions(file: File, options: FileBlake3Options = {}): Promise<string> {
  if (options.signal?.aborted) return Promise.reject(new Error(t('已取消')));
  if (options.useWorker !== false && typeof Worker !== 'undefined') {
    return computeFileBlake3WithWorker(file, options);
  }
  return localHashResult(computeFileBlake3Local(file, options.signal, options.onProgress), options.signal);
}
