import { useCallback, useEffect, useMemo, useRef, useState, type CSSProperties } from 'react';
import {
  App as AntApp,
  Button,
  ConfigProvider,
  Dropdown,
  Empty,
  Input,
  Layout,
  Modal,
  Popconfirm,
  Select,
  Space,
  Spin,
  Tag,
  Tooltip,
  Tree,
  Typography,
  theme as antdTheme,
  type MenuProps,
} from 'antd';
import {
  DeleteOutlined,
  EditOutlined,
  ExportOutlined,
  FileAddOutlined,
  FileTextOutlined,
  FolderAddOutlined,
  FolderOpenOutlined,
  FolderOutlined,
  BugOutlined,
  ImportOutlined,
  MoonOutlined,
  ReloadOutlined,
  SettingOutlined,
  SunOutlined,
  SwapOutlined,
} from '@ant-design/icons';
import { MdEditor, type UploadImgCallBack } from 'md-editor-rt';
import zhCN from 'antd/locale/zh_CN';
import 'md-editor-rt/lib/style.css';
import {
  ipcRequest,
  isIpcMockMode,
  subscribeIpcEvent,
  type AppInfo,
  type DialogFilter,
} from './ipc';
import {
  collectDirKeys,
  fileNameOf,
  filterTree,
  flattenTree,
  highlightName,
  isPathInside,
  normalizeRelPathInput,
  normalizeTreeNodes,
  parentDirOf,
  replacePathPrefix,
  type UiTreeNode,
} from './tree';
import { setPreviewDocRelPath } from './previewMapping';

const { Sider, Content } = Layout;

const THEME_KEY = 'localdocs:theme';
const MAX_IMAGE_SIZE = 5 * 1024 * 1024;
const SAVE_DEBOUNCE_MS = 800;
const ZIP_FILTERS: DialogFilter[] = [{ name: 'ZIP 压缩包', extensions: ['zip'] }];

type ColorMode = 'light' | 'dark';
type SaveState = 'idle' | 'dirty' | 'saving' | 'saved' | 'error';

type OpenDoc = {
  relPath: string;
  content: string;
  mtime: number;
};

type CreateDialogState = {
  kind: 'doc' | 'dir';
  name: string;
  parentDir: string;
};

type MoveDialogState = {
  node: UiTreeNode;
  destDir: string;
};

type ImportDialogState = {
  zipFilePath: string;
  destDir: string;
};

function toErrorMessage(error: unknown): string {
  if (error instanceof Error) {
    return error.message;
  }
  if (typeof error === 'string') {
    return error;
  }
  if (typeof error === 'object' && error !== null && 'message' in error) {
    const value = (error as { message?: unknown }).message;
    if (typeof value === 'string') {
      return value;
    }
  }
  return '未知错误';
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function readFileAsBase64(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => reject(reader.error ?? new Error('读取图片失败'));
    reader.onload = () => {
      if (typeof reader.result !== 'string') {
        reject(new Error('图片读取结果不是文本数据'));
        return;
      }
      const commaIndex = reader.result.lastIndexOf(',');
      resolve(commaIndex >= 0 ? reader.result.slice(commaIndex + 1) : reader.result);
    };
    reader.readAsDataURL(file);
  });
}

function validateSimpleName(value: string): string {
  const trimmed = value.trim();
  if (!trimmed) {
    throw new Error('名称不能为空');
  }
  if (/[\\/]/.test(trimmed) || trimmed === '.' || trimmed === '..') {
    throw new Error('名称不能包含路径分隔符');
  }
  return trimmed;
}

function toTreeItem(node: UiTreeNode): {
  key: string;
  title: string;
  isLeaf: boolean;
  children?: ReturnType<typeof toTreeItem>[];
} {
  return {
    key: node.key,
    title: node.name,
    isLeaf: node.type === 'file',
    children: node.children.length > 0 ? node.children.map(toTreeItem) : undefined,
  };
}

function readInitialColorMode(): ColorMode {
  const stored = window.localStorage.getItem(THEME_KEY);
  if (stored === 'light' || stored === 'dark') {
    return stored;
  }
  return window.matchMedia?.('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
}

export default function App(): JSX.Element {
  const [colorMode, setColorMode] = useState<ColorMode>(readInitialColorMode);

  useEffect(() => {
    window.localStorage.setItem(THEME_KEY, colorMode);
    document.body.dataset.theme = colorMode;
  }, [colorMode]);

  return (
    <ConfigProvider
      locale={zhCN}
      theme={{
        algorithm: colorMode === 'dark' ? antdTheme.darkAlgorithm : antdTheme.defaultAlgorithm,
        token: {
          colorPrimary: '#2f6feb',
          borderRadius: 8,
          fontSize: 14,
        },
      }}
    >
      <AntApp>
        <Workspace colorMode={colorMode} onColorModeChange={setColorMode} />
      </AntApp>
    </ConfigProvider>
  );
}

function Workspace({ colorMode, onColorModeChange }: {
  colorMode: ColorMode;
  onColorModeChange: (mode: ColorMode) => void;
}): JSX.Element {
  const { message, modal } = AntApp.useApp();
  const mockMode = useMemo(() => isIpcMockMode(), []);

  const [tree, setTree] = useState<UiTreeNode[]>([]);
  const [loadingTree, setLoadingTree] = useState(false);
  const [expandedKeys, setExpandedKeys] = useState<string[]>([]);
  const [keyword, setKeyword] = useState('');
  const [selectedPath, setSelectedPath] = useState('');
  const [selectedDir, setSelectedDir] = useState('');

  const [doc, setDoc] = useState<OpenDoc | null>(null);
  const [editorValue, setEditorValue] = useState('');
  const [saveState, setSaveState] = useState<SaveState>('idle');
  const [loadingDoc, setLoadingDoc] = useState(false);

  const [appInfo, setAppInfo] = useState<AppInfo | null>(null);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [createDialog, setCreateDialog] = useState<CreateDialogState | null>(null);
  const [moveDialog, setMoveDialog] = useState<MoveDialogState | null>(null);
  const [importDialog, setImportDialog] = useState<ImportDialogState | null>(null);

  const docRef = useRef<OpenDoc | null>(null);
  const dirtyRef = useRef(false);
  const saveTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const saveChainRef = useRef<Promise<void>>(Promise.resolve());
  const appInfoRef = useRef<AppInfo | null>(null);
  const renameInputRef = useRef('');
  const initializedRef = useRef(false);

  const loadTree = useCallback(async (forceRefresh = false) => {
    setLoadingTree(true);
    try {
      const result = await ipcRequest('tree:init', { forceRefresh });
      const normalized = normalizeTreeNodes(result);
      setTree(normalized);
      setExpandedKeys((previous) => (previous.length > 0 ? previous : collectDirKeys(normalized).slice(0, 8)));
    } catch (error) {
      message.error(`加载目录失败：${toErrorMessage(error)}`);
    } finally {
      setLoadingTree(false);
    }
  }, [message]);

  const queueSave = useCallback((relPath: string, content: string) => {
    const task = saveChainRef.current
      .catch(() => undefined)
      .then(async () => {
        if (docRef.current?.relPath === relPath) {
          setSaveState('saving');
        }
        const result = await ipcRequest('doc:save', { relPath, content });
        if (docRef.current?.relPath === relPath) {
          const isSameContent = docRef.current.content === content;
          if (isSameContent) {
            dirtyRef.current = false;
          }
          docRef.current.mtime = result.mtime;
          setDoc((previous) =>
            previous?.relPath === relPath ? { ...previous, mtime: result.mtime } : previous,
          );
          setSaveState(isSameContent ? 'saved' : 'dirty');
        }
      });

    saveChainRef.current = task.catch(() => undefined);
    return task;
  }, []);

  const flushCurrentDocument = useCallback(async () => {
    if (saveTimerRef.current !== null) {
      clearTimeout(saveTimerRef.current);
      saveTimerRef.current = null;
    }
    const current = docRef.current;
    if (!current || !dirtyRef.current) {
      return;
    }
    dirtyRef.current = false;
    try {
      await queueSave(current.relPath, current.content);
    } catch (error) {
      dirtyRef.current = true;
      setSaveState('error');
      throw error;
    }
  }, [queueSave]);

  const openDocument = useCallback(async (relPath: string) => {
    try {
      await flushCurrentDocument();
    } catch (error) {
      message.error(`当前文档保存失败，已取消切换：${toErrorMessage(error)}`);
      return;
    }

    setLoadingDoc(true);
    try {
      const result = await ipcRequest('doc:read', { relPath });
      const nextDoc: OpenDoc = { relPath, content: result.content, mtime: result.mtime };
      setPreviewDocRelPath(relPath);
      docRef.current = nextDoc;
      dirtyRef.current = false;
      setDoc(nextDoc);
      setEditorValue(result.content);
      setSelectedPath(relPath);
      setSelectedDir(parentDirOf(relPath));
      setSaveState('saved');
    } catch (error) {
      message.error(`打开文档失败：${toErrorMessage(error)}`);
    } finally {
      setLoadingDoc(false);
    }
  }, [flushCurrentDocument, message]);

  const handleEditorChange = useCallback((value: string) => {
    setEditorValue(value);
    const current = docRef.current;
    if (!current) {
      return;
    }
    current.content = value;
    dirtyRef.current = true;
    setSaveState('dirty');

    if (saveTimerRef.current !== null) {
      clearTimeout(saveTimerRef.current);
    }
    saveTimerRef.current = setTimeout(() => {
      saveTimerRef.current = null;
      const snapshot = docRef.current;
      if (!snapshot) {
        return;
      }
      void queueSave(snapshot.relPath, snapshot.content).catch((error: unknown) => {
        dirtyRef.current = true;
        setSaveState('error');
        message.error(`保存失败：${toErrorMessage(error)}`);
      });
    }, SAVE_DEBOUNCE_MS);
  }, [message, queueSave]);

  const handleManualSave = useCallback(() => {
    void flushCurrentDocument().catch((error: unknown) => {
      message.error(`保存失败：${toErrorMessage(error)}`);
    });
  }, [flushCurrentDocument, message]);

  const openDevTools = useCallback(async () => {
    try {
      const opened = await ipcRequest('devtools:open', {});
      if (opened) {
        message.success('已打开 WebView2 控制台');
      } else {
        message.warning('当前环境不支持打开控制台');
      }
    } catch (error) {
      message.error(`打开控制台失败：${toErrorMessage(error)}`);
    }
  }, [message]);

  const handleExternalDocChange = useCallback(async (payload: unknown) => {
    const current = docRef.current;
    if (!current) {
      return;
    }
    let changedPath: string | undefined;
    if (typeof payload === 'string') {
      changedPath = payload;
    } else if (isRecord(payload) && typeof payload.relPath === 'string') {
      changedPath = payload.relPath;
    }
    if (changedPath && changedPath !== current.relPath) {
      return;
    }
    if (dirtyRef.current) {
      message.warning('当前文档有未保存修改，已忽略外部更新');
      return;
    }
    try {
      const result = await ipcRequest('doc:read', { relPath: current.relPath });
      const nextDoc: OpenDoc = { relPath: current.relPath, content: result.content, mtime: result.mtime };
      docRef.current = nextDoc;
      setDoc(nextDoc);
      setEditorValue(result.content);
      setSaveState('saved');
    } catch (error) {
      message.error(`同步外部变更失败：${toErrorMessage(error)}`);
    }
  }, [message]);

  const handleUpload = useCallback(async (files: File[], callback: UploadImgCallBack) => {
    const uploadedPaths: string[] = [];
    const currentDoc = docRef.current;
    if (!currentDoc) {
      message.warning('请先打开一篇文档，再上传图片');
      callback(uploadedPaths);
      return;
    }

    for (const file of files) {
      try {
        if (file.size <= MAX_IMAGE_SIZE) {
          const base64 = await readFileAsBase64(file);
          const result = await ipcRequest('asset:upload', {
            docRelPath: currentDoc.relPath,
            fileName: file.name,
            base64,
          });
          uploadedPaths.push(result.mdRelPath);
          continue;
        }

        let info = appInfoRef.current;
        if (!info) {
          info = await ipcRequest('app:info', {});
          appInfoRef.current = info;
          setAppInfo(info);
        }
        if (!info.uploadEndpoint) {
          throw new Error('当前环境未提供本地图片上传端点（超过 5MB）');
        }

        const url = new URL(info.uploadEndpoint, window.location.href);
        url.searchParams.set('token', info.uploadToken);
        url.searchParams.set('doc', currentDoc.relPath);
        url.searchParams.set('fileName', file.name);

        const response = await fetch(url.toString(), {
          method: 'POST',
          body: file,
        });
        if (!response.ok) {
          throw new Error(`HTTP ${response.status} ${response.statusText}`);
        }
        const payload: unknown = await response.json();
        const mdRelPath = isRecord(payload) && typeof payload.mdRelPath === 'string' ? payload.mdRelPath : undefined;
        if (!mdRelPath) {
          throw new Error('上传接口未返回 mdRelPath');
        }
        uploadedPaths.push(mdRelPath);
      } catch (error) {
        message.error(`上传 ${file.name} 失败：${toErrorMessage(error)}`);
      }
    }

    callback(uploadedPaths);
  }, [message]);

  const updateOpenDocPath = useCallback((oldPath: string, newPath: string) => {
    const current = docRef.current;
    if (current && isPathInside(current.relPath, oldPath)) {
      const nextRelPath = replacePathPrefix(current.relPath, oldPath, newPath);
      const updated: OpenDoc = { ...current, relPath: nextRelPath };
      docRef.current = updated;
      setDoc(updated);
      setSelectedPath(nextRelPath);
      setPreviewDocRelPath(nextRelPath);
    }
    setSelectedDir((previous) => (previous ? replacePathPrefix(previous, oldPath, newPath) : previous));
  }, []);

  const revealEntry = useCallback(async (node: UiTreeNode) => {
    try {
      const ok = await ipcRequest('shell:reveal', { relPath: node.relPath });
      if (!ok) {
        message.warning('当前环境无法打开文件管理器');
      }
    } catch (error) {
      message.error(`打开位置失败：${toErrorMessage(error)}`);
    }
  }, [message]);

  const exportEntry = useCallback(async (node: UiTreeNode) => {
    try {
      const baseName = fileNameOf(node.relPath).replace(/\.md$/i, '');
      const pickedPath = await ipcRequest('dialog:saveFile', {
        title: '选择 ZIP 保存位置',
        defaultName: `${baseName}.zip`,
        filters: ZIP_FILTERS,
      });
      const saveAsPath = pickedPath.filePath;
      if (!saveAsPath) {
        return;
      }
      const ok = await ipcRequest('archive:export', {
        targetRelPath: node.relPath,
        saveAsPath,
      });
      if (ok) {
        message.success('导出完成');
      } else {
        message.error('导出失败');
      }
    } catch (error) {
      message.error(`导出失败：${toErrorMessage(error)}`);
    }
  }, [message]);

  const deleteEntry = useCallback(async (node: UiTreeNode) => {
    try {
      const ok = await ipcRequest('doc:delete', { relPath: node.relPath });
      if (!ok) {
        message.error('删除失败');
        return;
      }
      const removable = (path: string): boolean => isPathInside(path, node.relPath);
      if (selectedPath && removable(selectedPath)) {
        if (saveTimerRef.current !== null) {
          clearTimeout(saveTimerRef.current);
          saveTimerRef.current = null;
        }
        docRef.current = null;
        dirtyRef.current = false;
        setDoc(null);
        setEditorValue('');
        setSelectedPath('');
        setSaveState('idle');
        setPreviewDocRelPath('');
      }
      setSelectedDir((previous) => (previous && removable(previous) ? '' : previous));
      await loadTree(false);
      message.success('已删除');
    } catch (error) {
      message.error(`删除失败：${toErrorMessage(error)}`);
    }
  }, [loadTree, message, selectedPath]);

  const performRename = useCallback(async (node: UiTreeNode) => {
    const newName = validateSimpleName(renameInputRef.current);
    const result = node.type === 'dir'
      ? await ipcRequest('dir:rename', { oldRelPath: node.relPath, newName })
      : await ipcRequest('doc:rename', { oldRelPath: node.relPath, newName });
    updateOpenDocPath(node.relPath, result.newRelPath);
    await loadTree(false);
    message.success('重命名成功');
  }, [loadTree, message, updateOpenDocPath]);

  const openRenameModal = useCallback((node: UiTreeNode) => {
    renameInputRef.current = node.name;
    modal.confirm({
      title: '重命名',
      content: (
        <Input
          defaultValue={node.name}
          autoFocus
          onChange={(event) => {
            renameInputRef.current = event.target.value;
          }}
          placeholder="文档请包含 .md 后缀"
        />
      ),
      okText: '确定',
      cancelText: '取消',
      onOk: async () => {
        try {
          await performRename(node);
        } catch (error) {
          message.error(`重命名失败：${toErrorMessage(error)}`);
          throw error;
        }
      },
    });
  }, [message, modal, performRename]);

  const openMoveModal = useCallback((node: UiTreeNode) => {
    setMoveDialog({ node, destDir: parentDirOf(node.relPath) });
  }, []);

  const handleMoveOk = useCallback(async () => {
    if (!moveDialog) {
      return;
    }
    try {
      const destDirRelPath = normalizeRelPathInput(moveDialog.destDir);
      const result = await ipcRequest('doc:move', {
        srcRelPath: moveDialog.node.relPath,
        destDirRelPath,
      });
      updateOpenDocPath(moveDialog.node.relPath, result.newRelPath);
      setMoveDialog(null);
      await loadTree(false);
      message.success('移动成功');
    } catch (error) {
      message.error(`移动失败：${toErrorMessage(error)}`);
    }
  }, [loadTree, message, moveDialog, updateOpenDocPath]);

  const handleCreateOk = useCallback(async () => {
    if (!createDialog) {
      return;
    }
    try {
      const name = validateSimpleName(createDialog.name);
      const parentDirRelPath = normalizeRelPathInput(createDialog.parentDir) || undefined;
      const action = createDialog.kind === 'doc' ? 'doc:create' : 'dir:create';
      const result = await ipcRequest(action, { parentDirRelPath, name });
      setCreateDialog(null);
      await loadTree(false);
      if (createDialog.kind === 'doc') {
        await openDocument(result.relPath);
      }
      message.success(createDialog.kind === 'doc' ? '文档已创建' : '文件夹已创建');
    } catch (error) {
      message.error(`创建失败：${toErrorMessage(error)}`);
    }
  }, [createDialog, loadTree, message, openDocument]);

  const startImport = useCallback(async () => {
    try {
      const pickedPath = await ipcRequest('dialog:openFile', {
        title: '选择 ZIP 压缩包',
        filters: ZIP_FILTERS,
      });
      const zipFilePath = pickedPath.filePath;
      if (!zipFilePath) {
        return;
      }
      setImportDialog({ zipFilePath, destDir: selectedDir });
    } catch (error) {
      message.error(`选择 ZIP 失败：${toErrorMessage(error)}`);
    }
  }, [message, selectedDir]);

  const handleImportOk = useCallback(async () => {
    if (!importDialog) {
      return;
    }
    try {
      const destDirRelPath = normalizeRelPathInput(importDialog.destDir);
      const ok = await ipcRequest('archive:import', {
        zipFilePath: importDialog.zipFilePath,
        destDirRelPath,
      });
      if (!ok) {
        message.error('导入失败');
        return;
      }
      setImportDialog(null);
      await loadTree(false);
      message.success('导入完成');
    } catch (error) {
      message.error(`导入失败：${toErrorMessage(error)}`);
    }
  }, [importDialog, loadTree, message]);

  const buildContextMenu = useCallback((node: UiTreeNode): MenuProps['items'] => [
    {
      key: 'rename',
      icon: <EditOutlined />,
      label: '重命名',
      onClick: ({ domEvent }) => {
        domEvent.stopPropagation();
        openRenameModal(node);
      },
    },
    {
      key: 'move',
      icon: <SwapOutlined />,
      label: '移动到目录',
      onClick: ({ domEvent }) => {
        domEvent.stopPropagation();
        openMoveModal(node);
      },
    },
    {
      key: 'reveal',
      icon: <FolderOpenOutlined />,
      label: '在资源管理器中打开',
      onClick: ({ domEvent }) => {
        domEvent.stopPropagation();
        void revealEntry(node);
      },
    },
    {
      key: 'export',
      icon: <ExportOutlined />,
      label: '导出 ZIP',
      onClick: ({ domEvent }) => {
        domEvent.stopPropagation();
        void exportEntry(node);
      },
    },
    {
      key: 'delete',
      icon: <DeleteOutlined />,
      danger: true,
      label: (
        <Popconfirm
          title={`确定删除“${node.name}”？`}
          description={node.type === 'dir' ? '目录及其中的文档将一并删除' : '同名 .assets 目录将一并删除'}
          okText="删除"
          cancelText="取消"
          onConfirm={() => {
            void deleteEntry(node);
          }}
        >
          <span onClick={(event) => event.stopPropagation()}>删除</span>
        </Popconfirm>
      ),
    },
  ], [deleteEntry, exportEntry, openMoveModal, openRenameModal, revealEntry]);

  const filteredTree = useMemo(() => filterTree(tree, keyword), [tree, keyword]);
  const nodeMap = useMemo(
    () => new Map(flattenTree(filteredTree).map((node) => [node.key, node] as const)),
    [filteredTree],
  );
  const treeData = useMemo(() => filteredTree.map(toTreeItem), [filteredTree]);

  useEffect(() => {
    if (initializedRef.current) {
      return;
    }
    initializedRef.current = true;
    void loadTree(true);
    void ipcRequest('app:info', {})
      .then((info) => {
        appInfoRef.current = info;
        setAppInfo(info);
      })
      .catch(() => undefined);
  }, [loadTree]);

  useEffect(() => {
    const offTree = subscribeIpcEvent('tree:changed', () => {
      void loadTree(false);
    });
    const offDoc = subscribeIpcEvent('doc:changed', (payload) => {
      void handleExternalDocChange(payload);
    });
    return () => {
      offTree();
      offDoc();
    };
  }, [handleExternalDocChange, loadTree]);

  useEffect(() => {
    if (!keyword.trim()) {
      return;
    }
    const matchedDirs = collectDirKeys(filteredTree);
    setExpandedKeys((previous) => [...new Set([...previous, ...matchedDirs])]);
  }, [filteredTree, keyword]);

  useEffect(() => () => {
    if (saveTimerRef.current !== null) {
      clearTimeout(saveTimerRef.current);
    }
  }, []);

  const statusMeta: { text: string; color: string } = doc
    ? saveState === 'saving'
      ? { text: '保存中…', color: 'processing' }
      : saveState === 'dirty'
        ? { text: '未保存', color: 'warning' }
        : saveState === 'error'
          ? { text: '保存失败', color: 'error' }
          : { text: '已保存', color: 'success' }
    : { text: '无文档', color: 'default' };

  const exportTarget = doc?.relPath ?? selectedDir;
  const exportNode: UiTreeNode | undefined = exportTarget
    ? {
        key: exportTarget,
        relPath: exportTarget,
        name: fileNameOf(exportTarget),
        type: doc?.relPath ? 'file' : 'dir',
        children: [],
      }
    : undefined;

  return (
    <Layout className="app-layout">
      <Sider className="app-sider" width={300} theme={colorMode === 'dark' ? 'dark' : 'light'}>
        <div className="brand">
          <div className="brand-mark">LD</div>
          <div>
            <div className="brand-title">本地文档</div>
            <div className="brand-subtitle">LocalDocs Desktop</div>
          </div>
        </div>

        <div className="sider-body">
          <div className="sider-search">
            <Input.Search
              allowClear
              placeholder="搜索文档或文件夹"
              value={keyword}
              onChange={(event) => setKeyword(event.target.value)}
              onSearch={(value) => setKeyword(value)}
            />
          </div>

          <div className="tree-toolbar">
            <div className="tree-toolbar-title">文档目录</div>
            <Space size={4}>
              <Tooltip title="新建文档">
                <Button
                  size="small"
                  type="text"
                  icon={<FileAddOutlined />}
                  aria-label="新建文档"
                  onClick={() => setCreateDialog({ kind: 'doc', name: '未命名文档.md', parentDir: selectedDir })}
                />
              </Tooltip>
              <Tooltip title="新建文件夹">
                <Button
                  size="small"
                  type="text"
                  icon={<FolderAddOutlined />}
                  aria-label="新建文件夹"
                  onClick={() => setCreateDialog({ kind: 'dir', name: '', parentDir: selectedDir })}
                />
              </Tooltip>
              <Tooltip title="导入 ZIP">
                <Button
                  size="small"
                  type="text"
                  icon={<ImportOutlined />}
                  aria-label="导入 ZIP"
                  onClick={() => {
                    void startImport();
                  }}
                />
              </Tooltip>
              <Tooltip title="刷新目录">
                <Button
                  size="small"
                  type="text"
                  icon={<ReloadOutlined />}
                  aria-label="刷新目录"
                  onClick={() => {
                    void loadTree(true);
                  }}
                />
              </Tooltip>
            </Space>
          </div>

          <div className="tree-wrapper">
            {tree.length === 0 && !loadingTree ? (
              <Empty className="tree-empty" image={Empty.PRESENTED_IMAGE_SIMPLE} description="暂无文档" />
            ) : (
              <Spin spinning={loadingTree} wrapperClassName="tree-spin">
                <Tree
                  blockNode
                  className="doc-tree"
                  treeData={treeData}
                  expandedKeys={expandedKeys}
                  selectedKeys={selectedPath ? [selectedPath] : selectedDir ? [selectedDir] : []}
                  onExpand={(keys) => setExpandedKeys(keys.map(String))}
                  onSelect={(keys) => {
                    const key = keys[0];
                    if (typeof key !== 'string') {
                      return;
                    }
                    const node = nodeMap.get(key);
                    if (!node) {
                      return;
                    }
                    if (node.type === 'file') {
                      void openDocument(node.relPath);
                    } else {
                      setSelectedDir(node.relPath);
                      setExpandedKeys((previous) =>
                        previous.includes(key) ? previous : [...previous, key],
                      );
                    }
                  }}
                  titleRender={(node) => {
                    const item = nodeMap.get(String(node.key));
                    if (!item) {
                      return node.title;
                    }
                    return (
                      <Dropdown
                        trigger={['contextMenu']}
                        menu={{ items: buildContextMenu(item) }}
                      >
                        <span className="tree-title" title={item.relPath}>
                          {item.type === 'dir' ? <FolderOutlined /> : <FileTextOutlined />}
                          <span className="tree-title-text">{highlightName(item.name, keyword)}</span>
                        </span>
                      </Dropdown>
                    );
                  }}
                />
              </Spin>
            )}
          </div>

          <div className="sider-footer">
            {mockMode ? (
              <Tag color="blue">浏览器预览 · Mock IPC</Tag>
            ) : (
              <Tag color="green">已连接本地宿主</Tag>
            )}
            <span className="sider-footer-hint">右键目录节点可重命名 / 移动 / 导出</span>
          </div>
        </div>
      </Sider>

      <Content className="app-content">
        <div className="editor-toolbar">
          <div className="doc-heading">
            <div className="doc-title">{doc ? fileNameOf(doc.relPath) : selectedDir ? fileNameOf(selectedDir) : '未打开文档'}</div>
            <div className="doc-path">{doc?.relPath ?? selectedDir ?? ''}</div>
          </div>
          <Space size={8} wrap>
            <Tag color={statusMeta.color}>{statusMeta.text}</Tag>
            <Tooltip title={colorMode === 'dark' ? '切换到浅色主题' : '切换到深色主题'}>
              <Button
                type="text"
                aria-label="切换主题"
                icon={colorMode === 'dark' ? <SunOutlined /> : <MoonOutlined />}
                onClick={() => onColorModeChange(colorMode === 'dark' ? 'light' : 'dark')}
              />
            </Tooltip>
            <Button
              icon={<ExportOutlined />}
              disabled={!exportNode}
              onClick={() => {
                if (exportNode) {
                  void exportEntry(exportNode);
                }
              }}
            >
              导出 ZIP
            </Button>
            <Tooltip title="打开 WebView2 控制台">
              <Button
                type="text"
                aria-label="打开控制台"
                icon={<BugOutlined />}
                onClick={() => void openDevTools()}
              />
            </Tooltip>
            <Tooltip title="设置">
              <Button
                type="text"
                aria-label="设置"
                icon={<SettingOutlined />}
                onClick={() => setSettingsOpen(true)}
              />
            </Tooltip>
          </Space>
        </div>

        <div className="editor-body">
          {doc ? (
            <Spin spinning={loadingDoc} wrapperClassName="editor-spin">
              <MdEditor
                id="localdocs-md-editor"
                value={editorValue}
                theme={colorMode}
                language="zh-CN"
                previewTheme="default"
                placeholder="开始撰写 Markdown，图片可直接粘贴或拖拽到编辑器…"
                style={{ height: '100%' } as CSSProperties}
                onChange={handleEditorChange}
                onSave={handleManualSave}
                onUploadImg={(files, callback) => {
                  void handleUpload(files, callback);
                }}
              />
            </Spin>
          ) : (
            <div className="editor-empty">
              <Empty
                description={
                  <Typography.Text type="secondary">
                    从左侧选择一篇 Markdown 文档，或点击“新建文档”开始写作
                  </Typography.Text>
                }
              />
            </div>
          )}
        </div>
      </Content>

      <Modal
        open={createDialog !== null}
        title={createDialog?.kind === 'dir' ? '新建文件夹' : '新建文档'}
        okText="创建"
        cancelText="取消"
        onCancel={() => setCreateDialog(null)}
        onOk={() => {
          void handleCreateOk();
        }}
      >
        <Space direction="vertical" size={12} style={{ width: '100%' }}>
          <Input
            addonBefore="父目录"
            placeholder="留空表示文档根目录"
            value={createDialog?.parentDir ?? ''}
            onChange={(event) =>
              setCreateDialog((previous) =>
                previous ? { ...previous, parentDir: event.target.value } : previous,
              )
            }
          />
          <Input
            addonBefore="名称"
            placeholder={createDialog?.kind === 'dir' ? '文件夹名称' : '例如：周报.md'}
            value={createDialog?.name ?? ''}
            onChange={(event) =>
              setCreateDialog((previous) =>
                previous ? { ...previous, name: event.target.value } : previous,
              )
            }
          />
        </Space>
      </Modal>

      <Modal
        open={moveDialog !== null}
        title="移动到目录"
        okText="移动"
        cancelText="取消"
        onCancel={() => setMoveDialog(null)}
        onOk={() => {
          void handleMoveOk();
        }}
      >
        <Typography.Paragraph type="secondary">
          输入目标目录相对路径，留空表示文档根目录。
        </Typography.Paragraph>
        <Input
          value={moveDialog?.destDir ?? ''}
          placeholder="例如：工作/归档"
          onChange={(event) =>
            setMoveDialog((previous) =>
              previous ? { ...previous, destDir: event.target.value } : previous,
            )
          }
        />
      </Modal>

      <Modal
        open={importDialog !== null}
        title="导入 ZIP"
        okText="导入"
        cancelText="取消"
        onCancel={() => setImportDialog(null)}
        onOk={() => {
          void handleImportOk();
        }}
      >
        <Space direction="vertical" size={12} style={{ width: '100%' }}>
          <Typography.Text type="secondary" ellipsis>
            {importDialog?.zipFilePath ?? ''}
          </Typography.Text>
          <Input
            addonBefore="目标目录"
            placeholder="留空表示文档根目录"
            value={importDialog?.destDir ?? ''}
            onChange={(event) =>
              setImportDialog((previous) =>
                previous ? { ...previous, destDir: event.target.value } : previous,
              )
            }
          />
        </Space>
      </Modal>

      <Modal open={settingsOpen} title="设置" footer={null} onCancel={() => setSettingsOpen(false)}>
        <Space direction="vertical" size={16} style={{ width: '100%' }}>
          <div className="setting-row">
            <span>界面主题</span>
            <Select<ColorMode>
              value={colorMode}
              onChange={onColorModeChange}
              style={{ width: 140 }}
              options={[
                { label: '浅色', value: 'light' },
                { label: '深色', value: 'dark' },
              ]}
            />
          </div>
          <div className="setting-row">
            <span>版本</span>
            <Typography.Text>{appInfo?.version ?? '未知'}</Typography.Text>
          </div>
          <div className="setting-row">
            <span>数据目录</span>
            <Typography.Text>{appInfo?.dataRoot ?? '未知'}</Typography.Text>
          </div>
          <div className="setting-row">
            <span>控制台地址</span>
            <Typography.Text copyable>{appInfo?.devToolsUrl || '未启用'}</Typography.Text>
          </div>
          <div className="setting-row">
            <span>图片上传端点</span>
            <Typography.Text>{appInfo?.uploadEndpoint || '未启用'}</Typography.Text>
          </div>
          <Typography.Text type="secondary">
            超过 5MB 的图片会直接 POST 到本地 HTTP 端点，避免 IPC 消息体过大。
          </Typography.Text>
        </Space>
      </Modal>
    </Layout>
  );
}
