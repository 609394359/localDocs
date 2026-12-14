import { config, type MarkdownItConfigPlugin } from 'md-editor-rt';

let activeDocRelPath = '';

export function setPreviewDocRelPath(relPath: string): void {
  activeDocRelPath = relPath.replace(/\\/g, '/');
}

function encodePathSegments(segments: string[]): string {
  return segments.map((segment) => encodeURIComponent(segment)).join('/');
}

/**
 * 只改预览渲染阶段的图片 src，不触碰编辑器中的 Markdown 原文。
 * 形如 ./2026周报.assets/xxx.webp 的引用会映射到 localdocs://docs/{当前目录}/...
 */
export function mapAssetSrcForPreview(src: string, docRelPath: string): string {
  if (!docRelPath || !src.startsWith('./')) {
    return src;
  }

  const docParts = docRelPath.split('/').filter((part) => part.length > 0);
  const docFileName = docParts.pop() ?? '';
  const docName = docFileName.replace(/\.md$/i, '');
  if (!docName) {
    return src;
  }

  const assetParts = src.slice(2).split('/').filter((part) => part.length > 0);
  const assetDir = assetParts[0] ?? '';
  if (assetDir !== `${docName}.assets` || assetParts.length < 2) {
    return src;
  }

  const localDocsPath = encodePathSegments([...docParts, assetDir, ...assetParts.slice(1)]);
  return `localdocs://docs/${localDocsPath}`;
}

interface RendererTokenLike {
  attrGet(name: string): string | null;
  attrSet(name: string, value: string): unknown;
}

interface RendererSelfLike {
  renderToken(tokens: RendererTokenLike[], index: number, options: unknown): string;
}

type ImageRendererRule = (
  tokens: RendererTokenLike[],
  index: number,
  options: unknown,
  env: unknown,
  self: RendererSelfLike,
) => string;

interface MarkdownItLike {
  renderer: {
    rules: {
      image?: ImageRendererRule;
    };
  };
}

const localDocsImagePlugin: MarkdownItConfigPlugin['plugin'] = (markdownIt: MarkdownItLike) => {
  const defaultRender: ImageRendererRule =
    markdownIt.renderer.rules.image ??
    ((tokens, index, options, _env, self) => self.renderToken(tokens, index, options));

  markdownIt.renderer.rules.image = (tokens, index, options, env, self) => {
    const token = tokens[index];
    const originalSrc = token?.attrGet('src');
    if (!token || !originalSrc) {
      return defaultRender(tokens, index, options, env, self);
    }

    const mappedSrc = mapAssetSrcForPreview(originalSrc, activeDocRelPath);
    if (mappedSrc === originalSrc) {
      return defaultRender(tokens, index, options, env, self);
    }

    token.attrSet('src', mappedSrc);
    try {
      return defaultRender(tokens, index, options, env, self);
    } finally {
      token.attrSet('src', originalSrc);
    }
  };
};

config({
  markdownItPlugins(plugins) {
    return [
      ...plugins,
      {
        type: 'localdocs-asset-preview',
        plugin: localDocsImagePlugin,
        options: {},
      },
    ];
  },
});
