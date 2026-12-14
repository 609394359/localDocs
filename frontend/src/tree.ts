import { createElement, type ReactNode } from 'react';
import type { TreeNode } from './ipc';

export interface UiTreeNode {
  key: string;
  relPath: string;
  name: string;
  type: 'dir' | 'file';
  children: UiTreeNode[];
  mtime?: number;
}

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function firstString(record: Record<string, unknown>, keys: string[]): string | undefined {
  for (const key of keys) {
    const value = record[key];
    if (typeof value === 'string') {
      return value;
    }
  }
  return undefined;
}

function toMtime(value: unknown): number | undefined {
  if (typeof value === 'number' && Number.isFinite(value)) {
    return value;
  }
  if (typeof value === 'string') {
    const parsed = Date.parse(value);
    return Number.isNaN(parsed) ? undefined : parsed;
  }
  return undefined;
}

export function normalizeRelPathInput(value: string): string {
  const trimmed = value.trim().replace(/\\/g, '/');
  if (/^[A-Za-z]:/.test(trimmed) || trimmed.includes('://')) {
    throw new Error('请输入文档根目录下的相对路径');
  }
  const parts = trimmed.split('/').filter((part) => part.length > 0 && part !== '.');
  if (parts.some((part) => part === '..')) {
    throw new Error('相对路径不能包含 ..');
  }
  return parts.join('/');
}

export function fileNameOf(relPath: string): string {
  const parts = normalizeRelPathInput(relPath).split('/');
  return parts[parts.length - 1] ?? relPath;
}

export function parentDirOf(relPath: string): string {
  const parts = normalizeRelPathInput(relPath).split('/');
  parts.pop();
  return parts.join('/');
}

export function isPathInside(path: string, parent: string): boolean {
  const child = normalizeRelPathInput(path);
  const root = normalizeRelPathInput(parent);
  return child === root || child.startsWith(`${root}/`);
}

export function replacePathPrefix(path: string, oldPrefix: string, newPrefix: string): string {
  if (path === oldPrefix) {
    return newPrefix;
  }
  if (path.startsWith(`${oldPrefix}/`)) {
    return `${newPrefix}/${path.slice(oldPrefix.length + 1)}`;
  }
  return path;
}

function normalizeNode(raw: unknown): UiTreeNode | undefined {
  if (!isRecord(raw)) {
    return undefined;
  }

  const relPath = firstString(raw, ['relPath', 'RelPath', 'path', 'Path']) ?? firstString(raw, ['key', 'Key']);
  const name = firstString(raw, ['name', 'Name', 'title', 'Title']);
  if (!relPath || !name) {
    return undefined;
  }

  const rawType = firstString(raw, ['type', 'Type']);
  const isDirectory =
    rawType === 'dir' || rawType === 'directory' || raw.type === 'dir' || raw.type === 'directory' || raw.isDir === true || raw.IsDir === true;
  const rawChildren = raw.children ?? raw.Children;
  const children = Array.isArray(rawChildren)
    ? rawChildren.map(normalizeNode).filter((node): node is UiTreeNode => node !== undefined)
    : [];

  const mtime = toMtime(raw.mtime ?? raw.Mtime ?? raw.lastWriteTime ?? raw.LastWriteTime);

  return {
    key: relPath,
    relPath,
    name,
    type: isDirectory ? 'dir' : 'file',
    children: isDirectory ? children : [],
    ...(mtime === undefined ? {} : { mtime }),
  };
}

export function normalizeTreeNodes(raw: unknown): UiTreeNode[] {
  const nodes = Array.isArray(raw) ? raw : [];
  return nodes.map(normalizeNode).filter((node): node is UiTreeNode => node !== undefined);
}

export function filterTree(nodes: UiTreeNode[], keyword: string): UiTreeNode[] {
  const query = keyword.trim().toLocaleLowerCase();
  if (!query) {
    return nodes;
  }

  const result: UiTreeNode[] = [];
  for (const node of nodes) {
    const selfMatched = node.name.toLocaleLowerCase().includes(query);
    const children = filterTree(node.children, query);
    if (selfMatched || children.length > 0) {
      result.push({
        ...node,
        children: selfMatched ? node.children : children,
      });
    }
  }
  return result;
}

export function flattenTree(nodes: UiTreeNode[]): UiTreeNode[] {
  const result: UiTreeNode[] = [];
  const visit = (current: UiTreeNode[]): void => {
    for (const node of current) {
      result.push(node);
      visit(node.children);
    }
  };
  visit(nodes);
  return result;
}

export function collectDirKeys(nodes: UiTreeNode[]): string[] {
  const keys: string[] = [];
  const visit = (current: UiTreeNode[]): void => {
    for (const node of current) {
      if (node.type === 'dir') {
        keys.push(node.key);
        visit(node.children);
      }
    }
  };
  visit(nodes);
  return keys;
}

export function highlightName(name: string, keyword: string): ReactNode {
  const query = keyword.trim();
  if (!query) {
    return name;
  }

  const lowerName = name.toLocaleLowerCase();
  const lowerQuery = query.toLocaleLowerCase();
  const parts: ReactNode[] = [];
  let cursor = 0;

  while (cursor < name.length) {
    const index = lowerName.indexOf(lowerQuery, cursor);
    if (index < 0) {
      parts.push(name.slice(cursor));
      break;
    }
    if (index > cursor) {
      parts.push(name.slice(cursor, index));
    }
    parts.push(
      createElement('mark', { key: `${index}-${parts.length}` }, name.slice(index, index + query.length)),
    );
    cursor = index + query.length;
  }

  return parts.length > 0 ? parts : name;
}

export function isTreeNode(value: unknown): value is UiTreeNode {
  return isRecord(value) && typeof value.relPath === 'string' && typeof value.name === 'string';
}

export function asTreeNode(value: unknown): UiTreeNode | undefined {
  return isTreeNode(value) ? value : undefined;
}

export function toTreeNodes(nodes: TreeNode[]): UiTreeNode[] {
  return normalizeTreeNodes(nodes);
}
