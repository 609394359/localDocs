export type NodeType = 'dir' | 'directory' | 'file';

/** 兼容后端 DTO（title/type:directory/lastWriteTime）与浏览器 Mock（name/type:dir/mtime）。 */
export interface TreeNode {
  key?: string;
  relPath: string;
  title?: string;
  name?: string;
  type: NodeType;
  children?: TreeNode[];
  mtime?: number;
  lastWriteTime?: number;
}

export interface DocReadResult {
  content: string;
  mtime: number;
}

export interface DocSaveResult {
  mtime: number;
}

export interface RenameResult {
  newRelPath: string;
}

export interface CreateResult {
  relPath: string;
}

export interface UploadResult {
  mdRelPath: string;
}

export interface AppInfo {
  version: string;
  uploadEndpoint: string;
  uploadToken: string;
  dataRoot: string;
  devToolsUrl: string;
}

export interface DialogFilter {
  name: string;
  extensions: string[];
}

export type IpcEventName = 'tree:changed' | 'doc:changed';

export interface IpcActionMap {
  'tree:init': {
    payload: { forceRefresh?: boolean };
    result: TreeNode[];
  };
  'doc:read': {
    payload: { relPath: string };
    result: DocReadResult;
  };
  'doc:save': {
    payload: { relPath: string; content: string };
    result: DocSaveResult;
  };
  'doc:rename': {
    payload: { oldRelPath: string; newName: string };
    result: RenameResult;
  };
  'dir:rename': {
    payload: { oldRelPath: string; newName: string };
    result: RenameResult;
  };
  'doc:move': {
    payload: { srcRelPath: string; destDirRelPath: string };
    result: RenameResult;
  };
  'doc:delete': {
    payload: { relPath: string };
    result: boolean;
  };
  'asset:upload': {
    payload: { docRelPath: string; fileName: string; base64: string };
    result: UploadResult;
  };
  'archive:export': {
    payload: { targetRelPath: string; saveAsPath: string };
    result: boolean;
  };
  'archive:import': {
    payload: { zipFilePath: string; destDirRelPath: string };
    result: boolean;
  };
  'app:info': {
    payload: Record<string, never>;
    result: AppInfo;
  };
  'doc:create': {
    payload: { parentDirRelPath?: string; name?: string };
    result: CreateResult;
  };
  'dir:create': {
    payload: { parentDirRelPath?: string; name: string };
    result: CreateResult;
  };
  'devtools:open': {
    payload: Record<string, never>;
    result: boolean;
  };
  'shell:reveal': {
    payload: { relPath: string };
    result: boolean;
  };
  'dialog:openFile': {
    payload: { title?: string; filters?: DialogFilter[] };
    result: { filePath: string };
  };
  'dialog:saveFile': {
    payload: { title?: string; defaultName?: string; filters?: DialogFilter[] };
    result: { filePath: string };
  };
}

type IpcAction = keyof IpcActionMap;

type PendingRequest = {
  resolve: (value: unknown) => void;
  reject: (reason: Error) => void;
  timer: ReturnType<typeof setTimeout>;
};

type EventHandler = (payload: unknown) => void;

type ExternalBridge = {
  sendMessage?: (message: string) => void;
  receiveMessage?: (callback: (message: string) => void) => void;
};

const REQUEST_TIMEOUT_MS = 30_000;
const pendingRequests = new Map<number, PendingRequest>();
const eventHandlers = new Map<IpcEventName, Set<EventHandler>>();
let nextCorrelationId = 1;
let listenerRegistered = false;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function getExternalBridge(): ExternalBridge | undefined {
  const candidate = (window as unknown as { external?: unknown }).external;
  return isRecord(candidate) ? (candidate as ExternalBridge) : undefined;
}

function parseMessage(raw: unknown): unknown {
  if (typeof raw === 'string') {
    try {
      return JSON.parse(raw) as unknown;
    } catch {
      return undefined;
    }
  }
  return raw;
}

function errorMessage(error: unknown): string {
  if (error instanceof Error) {
    return error.message;
  }
  if (typeof error === 'string') {
    return error;
  }
  if (isRecord(error) && typeof error.message === 'string') {
    return error.message;
  }
  return 'IPC 请求失败';
}

function emitEvent(event: IpcEventName, payload: unknown): void {
  const handlers = eventHandlers.get(event);
  if (!handlers) {
    return;
  }
  for (const handler of [...handlers]) {
    try {
      handler(payload);
    } catch (error) {
      console.error(`IPC 事件 ${event} 的订阅回调执行失败`, error);
    }
  }
}

function handleMessage(raw: unknown): void {
  const message = parseMessage(raw);
  if (!isRecord(message)) {
    return;
  }

  if (typeof message.event === 'string' && (message.event === 'tree:changed' || message.event === 'doc:changed')) {
    emitEvent(message.event, 'payload' in message ? message.payload : message.data);
    return;
  }

  if ((typeof message.id !== 'string' && typeof message.id !== 'number') || typeof message.ok !== 'boolean') {
    return;
  }

  const correlationId = Number(message.id);
  if (!Number.isInteger(correlationId)) {
    return;
  }

  const pending = pendingRequests.get(correlationId);
  if (!pending) {
    return;
  }
  pendingRequests.delete(correlationId);
  clearTimeout(pending.timer);

  if (message.ok) {
    pending.resolve(message.data);
  } else {
    pending.reject(new Error(errorMessage(message.error)));
  }
}

function ensureListener(): void {
  if (listenerRegistered) {
    return;
  }
  const bridge = getExternalBridge();
  if (typeof bridge?.receiveMessage !== 'function') {
    return;
  }
  bridge.receiveMessage((message: string) => handleMessage(message));
  listenerRegistered = true;
}

export function isIpcMockMode(): boolean {
  const bridge = getExternalBridge();
  return typeof bridge?.sendMessage !== 'function' || typeof bridge?.receiveMessage !== 'function';
}

export function subscribeIpcEvent(event: IpcEventName, handler: EventHandler): () => void {
  const handlers = eventHandlers.get(event) ?? new Set<EventHandler>();
  handlers.add(handler);
  eventHandlers.set(event, handlers);

  return () => {
    handlers.delete(handler);
    if (handlers.size === 0) {
      eventHandlers.delete(event);
    }
  };
}

function normalizeRelPath(value: string): string {
  const parts = value.replace(/\\/g, '/').split('/').filter((part) => part.length > 0 && part !== '.');
  if (parts.some((part) => part === '..')) {
    throw new Error('相对路径不能包含 ..');
  }
  return parts.join('/');
}

function joinRelPath(parent: string | undefined, name: string): string {
  const cleanParent = parent ? normalizeRelPath(parent) : '';
  const cleanName = normalizeRelPath(name);
  if (!cleanName) {
    throw new Error('名称不能为空');
  }
  return cleanParent ? `${cleanParent}/${cleanName}` : cleanName;
}

function baseName(relPath: string): string {
  const parts = normalizeRelPath(relPath).split('/');
  return parts[parts.length - 1] ?? relPath;
}

function createInitialTree(): TreeNode[] {
  const now = Date.now();
  return [
    {
      relPath: '欢迎使用.md',
      name: '欢迎使用.md',
      type: 'file',
      children: [],
      mtime: now,
    },
    {
      relPath: '工作',
      name: '工作',
      type: 'dir',
      mtime: now,
      children: [
        {
          relPath: '工作/2026周报.md',
          name: '2026周报.md',
          type: 'file',
          children: [],
          mtime: now,
        },
      ],
    },
  ];
}

function createInitialDocs(): Map<string, string> {
  return new Map<string, string>([
    [
      '欢迎使用.md',
      [
        '# 欢迎使用本地文档',
        '',
        '这是一个用于浏览器预览的 Mock 文档。',
        '',
        '- 左侧目录树支持搜索、新建、重命名、移动和删除。',
        '- 编辑内容会在停止输入 800ms 后自动保存。',
        '- 在桌面宿主中运行时，所有操作会经 IPC 交给本地后端处理。',
        '',
        '> 当前处于浏览器预览模式，图片上传与系统文件对话框受浏览器能力限制。',
      ].join('\n'),
    ],
    [
      '工作/2026周报.md',
      ['# 2026 周报', '', '在这里记录本周的工作内容。'].join('\n'),
    ],
  ]);
}

const mockState = {
  tree: createInitialTree(),
  docs: createInitialDocs(),
};

function mockRemoveNode(nodes: TreeNode[], relPath: string): TreeNode[] {
  return nodes
    .filter((node) => node.relPath !== relPath)
    .map((node) => ({ ...node, children: node.children ? mockRemoveNode(node.children, relPath) : undefined }));
}

function mockInsertNode(nodes: TreeNode[], node: TreeNode, parentDirRelPath: string): TreeNode[] {
  if (!parentDirRelPath) {
    return [...nodes, node];
  }
  return nodes.map((current) => {
    if (current.type !== 'dir' || current.relPath !== parentDirRelPath) {
      return {
        ...current,
        children: current.children ? mockInsertNode(current.children, node, parentDirRelPath) : current.children,
      };
    }
    return {
      ...current,
      children: [...(current.children ?? []), node],
    };
  });
}

function mockRewriteTreePaths(nodes: TreeNode[], oldPrefix: string, newPrefix: string): TreeNode[] {
  return nodes.map((node) => {
    const isSelf = node.relPath === oldPrefix;
    const isDescendant = node.relPath.startsWith(`${oldPrefix}/`);
    if (!isSelf && !isDescendant) {
      return node;
    }
    const relPath = `${newPrefix}${node.relPath.slice(oldPrefix.length)}`;
    return {
      ...node,
      relPath,
      name: baseName(relPath),
      children: node.children ? mockRewriteTreePaths(node.children, oldPrefix, newPrefix) : node.children,
    };
  });
}

function mockRewriteDocKeys(oldPrefix: string, newPrefix: string): void {
  for (const [key, content] of [...mockState.docs.entries()]) {
    if (key !== oldPrefix && !key.startsWith(`${oldPrefix}/`)) {
      continue;
    }
    mockState.docs.delete(key);
    mockState.docs.set(`${newPrefix}${key.slice(oldPrefix.length)}`, content);
  }
}

function mockHasEntry(relPath: string): boolean {
  const exists = (nodes: TreeNode[]): boolean =>
    nodes.some((node) => node.relPath === relPath || (node.children ? exists(node.children) : false));
  return mockState.docs.has(relPath) || exists(mockState.tree);
}

function mockUpdateMtime(nodes: TreeNode[], relPath: string, mtime: number): TreeNode[] {
  return nodes.map((node) => ({
    ...node,
    ...(node.relPath === relPath ? { mtime } : {}),
    children: node.children ? mockUpdateMtime(node.children, relPath, mtime) : node.children,
  }));
}

function mockRequest<K extends IpcAction>(action: K, payload: IpcActionMap[K]['payload']): IpcActionMap[K]['result'] {
  switch (action) {
    case 'app:info':
      return {
        version: '1.0.1（浏览器预览）',
        uploadEndpoint: '',
        uploadToken: '',
        dataRoot: './data',
        devToolsUrl: '',
      } as IpcActionMap[K]['result'];

    case 'tree:init': {
      const { forceRefresh } = payload as IpcActionMap['tree:init']['payload'];
      if (forceRefresh) {
        mockState.tree = createInitialTree();
      }
      return structuredClone(mockState.tree) as IpcActionMap[K]['result'];
    }

    case 'doc:read': {
      const { relPath } = payload as IpcActionMap['doc:read']['payload'];
      const content = mockState.docs.get(relPath);
      if (content === undefined) {
        throw new Error(`Mock 中不存在文档：${relPath}`);
      }
      return { content, mtime: Date.now() } as IpcActionMap[K]['result'];
    }

    case 'doc:save': {
      const { relPath, content } = payload as IpcActionMap['doc:save']['payload'];
      mockState.docs.set(relPath, content);
      const mtime = Date.now();
      mockState.tree = mockUpdateMtime(mockState.tree, relPath, mtime);
      return { mtime } as IpcActionMap[K]['result'];
    }

    case 'doc:rename':
    case 'dir:rename': {
      const { oldRelPath, newName } = payload as IpcActionMap['doc:rename']['payload'];
      const parent = oldRelPath.includes('/') ? oldRelPath.slice(0, oldRelPath.lastIndexOf('/')) : '';
      const newRelPath = joinRelPath(parent, newName);
      if (!mockHasEntry(oldRelPath)) {
        throw new Error(`Mock 中不存在节点：${oldRelPath}`);
      }
      mockRewriteDocKeys(oldRelPath, newRelPath);
      mockState.tree = mockRewriteTreePaths(mockState.tree, oldRelPath, newRelPath);
      queueMicrotask(() => emitEvent('tree:changed', { relPath: newRelPath }));
      return { newRelPath } as IpcActionMap[K]['result'];
    }

    case 'doc:move': {
      const { srcRelPath, destDirRelPath } = payload as IpcActionMap['doc:move']['payload'];
      const newRelPath = joinRelPath(destDirRelPath, baseName(srcRelPath));
      if (!mockHasEntry(srcRelPath)) {
        throw new Error(`Mock 中不存在节点：${srcRelPath}`);
      }
      mockRewriteDocKeys(srcRelPath, newRelPath);
      const moving = mockState.tree.find((node) => node.relPath === srcRelPath);
      if (!moving) {
        throw new Error(`Mock 中不存在节点：${srcRelPath}`);
      }
      const movedNode = mockRewriteTreePaths([moving], srcRelPath, newRelPath)[0];
      if (!movedNode) {
        throw new Error(`Mock 中不存在节点：${srcRelPath}`);
      }
      mockState.tree = mockInsertNode(mockRemoveNode(mockState.tree, srcRelPath), movedNode, destDirRelPath);
      queueMicrotask(() => emitEvent('tree:changed', { relPath: newRelPath }));
      return { newRelPath } as IpcActionMap[K]['result'];
    }

    case 'doc:delete': {
      const { relPath } = payload as IpcActionMap['doc:delete']['payload'];
      for (const key of [...mockState.docs.keys()]) {
        if (key === relPath || key.startsWith(`${relPath}/`)) {
          mockState.docs.delete(key);
        }
      }
      mockState.tree = mockRemoveNode(mockState.tree, relPath);
      queueMicrotask(() => emitEvent('tree:changed', { relPath }));
      return true as IpcActionMap[K]['result'];
    }

    case 'asset:upload': {
      const { fileName, base64 } = payload as IpcActionMap['asset:upload']['payload'];
      const extension = fileName.toLowerCase().split('.').pop() ?? 'png';
      const mime =
        extension === 'jpg' || extension === 'jpeg'
          ? 'image/jpeg'
          : extension === 'gif'
            ? 'image/gif'
            : extension === 'webp'
              ? 'image/webp'
              : 'image/png';
      const cleanBase64 = base64.includes(',') ? base64.slice(base64.lastIndexOf(',') + 1) : base64;
      return { mdRelPath: `data:${mime};base64,${cleanBase64}` } as IpcActionMap[K]['result'];
    }

    case 'doc:create': {
      const { parentDirRelPath, name } = payload as IpcActionMap['doc:create']['payload'];
      const fileName = name?.trim() || '未命名文档.md';
      const relPath = joinRelPath(parentDirRelPath, fileName);
      mockState.docs.set(relPath, `# ${baseName(relPath).replace(/\.md$/i, '')}\n`);
      mockState.tree = mockInsertNode(
        mockState.tree,
        { relPath, name: baseName(relPath), type: 'file', children: [], mtime: Date.now() },
        parentDirRelPath ?? '',
      );
      queueMicrotask(() => emitEvent('tree:changed', { relPath }));
      return { relPath } as IpcActionMap[K]['result'];
    }

    case 'dir:create': {
      const { parentDirRelPath, name } = payload as IpcActionMap['dir:create']['payload'];
      const relPath = joinRelPath(parentDirRelPath, name);
      mockState.tree = mockInsertNode(
        mockState.tree,
        { relPath, name: baseName(relPath), type: 'dir', children: [], mtime: Date.now() },
        parentDirRelPath ?? '',
      );
      queueMicrotask(() => emitEvent('tree:changed', { relPath }));
      return { relPath } as IpcActionMap[K]['result'];
    }

    case 'devtools:open':
    case 'shell:reveal':
      return false as IpcActionMap[K]['result'];

    case 'dialog:openFile':
    case 'dialog:saveFile':
    case 'archive:export':
    case 'archive:import':
      throw new Error('浏览器预览模式未接入系统文件对话框和 ZIP 归档，请在桌面宿主中使用。');

    default:
      throw new Error(`Mock IPC 不支持的指令：${String(action)}`);
  }
}

function sendRequest<K extends IpcAction>(action: K, payload: IpcActionMap[K]['payload']): Promise<IpcActionMap[K]['result']> {
  if (isIpcMockMode()) {
    return new Promise((resolve, reject) => {
      setTimeout(() => {
        try {
          resolve(mockRequest(action, payload));
        } catch (error) {
          reject(new Error(errorMessage(error)));
        }
      }, 0);
    });
  }

  ensureListener();
  const bridge = getExternalBridge();
  if (typeof bridge?.sendMessage !== 'function') {
    return Promise.reject(new Error('宿主未提供 window.external.sendMessage'));
  }

  const id = nextCorrelationId++;
  return new Promise<IpcActionMap[K]['result']>((resolve, reject) => {
    const timer = setTimeout(() => {
      pendingRequests.delete(id);
      reject(new Error(`IPC 请求超时：${action}`));
    }, REQUEST_TIMEOUT_MS);

    pendingRequests.set(id, {
      resolve: (value) => resolve(value as IpcActionMap[K]['result']),
      reject,
      timer,
    });

    try {
      bridge.sendMessage?.(JSON.stringify({ id: String(id), action, payload }));
    } catch (error) {
      clearTimeout(timer);
      pendingRequests.delete(id);
      reject(new Error(errorMessage(error)));
    }
  });
}

export function ipcRequest<K extends IpcAction>(
  action: K,
  payload: IpcActionMap[K]['payload'],
): Promise<IpcActionMap[K]['result']> {
  return sendRequest(action, payload);
}
