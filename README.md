# 本地文档系统

一个基于 Photino + React 的跨平台单机 Markdown 文档管理桌面应用。所有文档和图片都保存在应用程序目录下的 `./data`，不依赖数据库或外部服务。

## 技术栈

- 桌面宿主：.NET 8 + Photino.NET 4.0.16
- 前端：React 18 + TypeScript + Vite 6
- UI：Ant Design 5
- Markdown 编辑器：md-editor-rt 7
- 图像处理：SixLabors.ImageSharp 4.1.4
- 进程通信：`window.external` 消息通道上的 correlationId Request/Response 协议
- 页面加载：宿主通过本地回环 HTTP 服务提供 `wwwroot`，避免 `file://` 下 ES Module 被 Chromium 拦截

## 主要功能

- 内存目录索引与前端实时搜索、高亮
- Markdown 文档新建、打开、保存、重命名、移动、删除
- 文档与同级同名 `.assets/` 目录联动
- 原子写入，避免异常退出导致文档损坏
- 图片粘贴/拖拽上传，自动压缩为 WebP，GIF 保留原始动画
- 大文件通过本地 HTTP 流式端点上传，绕过 IPC 消息体限制
- `localdocs://` 自定义协议预览本地图片，Markdown 原文仍保持标准相对路径
- 带完整资源的 ZIP 导入导出
- 外部文件系统变更通过 `FileSystemWatcher` 增量同步
- 浅色/深色主题与浏览器预览 Mock 模式

## 目录结构

```text
.
├── 开发文档.md
├── LocalDocs.sln
├── README.md
├── frontend/
│   ├── src/
│   │   ├── App.tsx              # 主界面与业务逻辑
│   │   ├── ipc.ts               # IPC 封装、类型与浏览器 Mock
│   │   ├── tree.ts              # 目录树转换、过滤与高亮
│   │   └── previewMapping.ts    # Markdown 预览图片路径映射
│   └── vite.config.ts           # 产物输出到后端 wwwroot
└── src/LocalDocs.Host/
    ├── Program.cs               # Photino 窗口与启动装配
    ├── AppDataPaths.cs          # data 目录初始化与 macOS .app 路径处理
    ├── Models/                  # IPC 与目录树 DTO
    ├── Services/                # 索引、文档、资源、归档和 IPC 服务
    └── wwwroot/                 # 前端构建产物
```

运行时生成的数据目录：

```text
<应用目录>/data/
├── docs/
│   ├── 欢迎使用.md
│   └── 工作/
│       ├── 2026周报.md
│       └── 2026周报.assets/
│           └── 20261212_123000_a1b2c3.webp
└── .meta/
    ├── config.json
    └── tmp/
```

macOS 打包为 `.app` 时，数据目录会自动放到 `.app` 同级，避免写入应用包内部。

## 环境要求

- .NET SDK 8.0 或更高版本
- Node.js 20+（推荐使用 Node.js 22）与 npm
- 操作系统内置 WebView：
  - Windows：WebView2
  - macOS：WKWebView
  - Linux：WebKitGTK

## 开发构建

前端产物会直接输出到 `src/LocalDocs.Host/wwwroot`，因此先构建前端，再构建或运行 .NET 宿主。

```bash
cd frontend
npm install
npm run build
```

```bash
cd ..
dotnet build LocalDocs.sln
dotnet run --project src/LocalDocs.Host
```

前端浏览器预览：

```bash
cd frontend
npm run dev
```

`npm run dev` 使用 Mock IPC，仅用于界面预览；文档读写、图片压缩、系统文件对话框和 ZIP 操作需要在桌面宿主中才能使用真实后端。

## 发布

所有平台先构建前端产物：

```bash
cd frontend
npm install
npm run build
cd ..
```

然后按目标平台执行发布命令（均为自包含部署，目标机器无需安装 .NET 运行时）：

### Windows x64

```bash
dotnet publish src/LocalDocs.Host/LocalDocs.Host.csproj \
  -c Release -r win-x64 \
  --self-contained true \
  -o publish/win-x64
```

```bash
dotnet publish src/LocalDocs.Host -c Release -r win-x64 --self-contained true -o publish/win-x64
.\publish\win-x64\LocalDocs.Host.exe
```

运行：

```powershell
.\publish\win-x64\LocalDocs.Host.exe
```

发布版为 GUI 子系统，双击不会弹出控制台窗口。

### macOS（Apple Silicon）

```bash
dotnet publish src/LocalDocs.Host/LocalDocs.Host.csproj \
  -c Release -r osx-arm64 \
  --self-contained true \
  -o publish/osx-arm64
```

运行：

```bash
chmod +x publish/osx-arm64/LocalDocs.Host
./publish/osx-arm64/LocalDocs.Host
```

### macOS（Intel）

```bash
dotnet publish src/LocalDocs.Host/LocalDocs.Host.csproj \
  -c Release -r osx-x64 \
  --self-contained true \
  -o publish/osx-x64
```

运行：

```bash
chmod +x publish/osx-x64/LocalDocs.Host
./publish/osx-x64/LocalDocs.Host
```

### Linux x64

```bash
dotnet publish src/LocalDocs.Host/LocalDocs.Host.csproj \
  -c Release -r linux-x64 \
  --self-contained true \
  -o publish/linux-x64
```

运行：

```bash
chmod +x publish/linux-x64/LocalDocs.Host
./publish/linux-x64/LocalDocs.Host
```

### 其他 RID

命令模板：

```bash
dotnet publish src/LocalDocs.Host/LocalDocs.Host.csproj \
  -c Release -r <RID> \
  --self-contained true \
  -o publish/<RID>
```

当前项目支持的 RID：`win-x64`、`osx-arm64`、`osx-x64`、`linux-x64`。发布目录中应保留 Photino 原生依赖和 `wwwroot`；应用首次启动会自动创建 `data` 目录。macOS 打包为 `.app` 时，数据目录会自动放到 `.app` 同级，避免写入应用包内部。

## IPC 接口

请求格式：

```json
{
  "id": "1",
  "action": "doc:read",
  "payload": { "relPath": "欢迎使用.md" }
}
```

成功响应：

```json
{
  "id": "1",
  "ok": true,
  "data": { "content": "# 欢迎使用", "mtime": 1765440000000 }
}
```

失败响应：

```json
{
  "id": "1",
  "ok": false,
  "error": "文档不存在"
}
```

服务端事件：

```json
{
  "event": "tree:changed",
  "data": { "tree": [] }
}
```

主要 action：

| Action | 请求参数 | 响应数据 |
| --- | --- | --- |
| `tree:init` | `{ forceRefresh?: boolean }` | `TreeNode[]` |
| `doc:read` | `{ relPath }` | `{ content, mtime }` |
| `doc:save` | `{ relPath, content }` | `{ mtime }` |
| `doc:rename` | `{ oldRelPath, newName }` | `{ newRelPath }` |
| `doc:move` | `{ srcRelPath, destDirRelPath }` | `{ newRelPath }` |
| `doc:delete` | `{ relPath }` | `boolean` |
| `asset:upload` | `{ docRelPath, fileName, base64 }` | `{ mdRelPath }` |
| `archive:export` | `{ targetRelPath, saveAsPath }` | `boolean` |
| `archive:import` | `{ zipFilePath, destDirRelPath }` | `boolean` |
| `app:info` | `{}` | `{ version, uploadEndpoint, uploadToken, dataRoot, devToolsUrl }` |
| `doc:create` | `{ parentDirRelPath?, name? }` | `{ relPath }` |
| `dir:create` | `{ parentDirRelPath?, name }` | `{ relPath }` |
| `dir:rename` | `{ oldRelPath, newName }` | `{ newRelPath }` |
| `devtools:open` | `{}` | `boolean` |
| `shell:reveal` | `{ relPath }` | `boolean` |
| `dialog:openFile` | `{ title?, filters? }` | `{ filePath }` |
| `dialog:saveFile` | `{ title?, defaultName?, filters? }` | `{ filePath }` |

## 图片处理流程

1. 编辑器拦截粘贴/拖拽的 `File[]`。
2. 不超过 5 MB 的图片转 Base64，走 `asset:upload`。
3. 超过 5 MB 的图片通过 `app:info` 获取一次性端点与 token，以原始二进制流 POST 到 `127.0.0.1` 临时端口。
4. 后端将长边限制为 1920 px，非 GIF 输出为质量 80 的 WebP；GIF 直接保存原始字节。
5. 图片写入同级同名 `.assets/`，返回 `./文档名.assets/文件名.webp`。
6. 预览阶段由 markdown-it 插件临时改写为 `localdocs://docs/...`，编辑器中的 Markdown 原文不变。

## 调试控制台

工具栏中的“虫”按钮会调用 `devtools:open`，在系统浏览器中打开 WebView2 远程调试页，可查看 Console、Network 和 DOM。

宿主启动时会自动分配一个回环端口，并配置：

```text
--remote-debugging-port=<随机端口> --remote-allow-origins=* --disable-gpu
```

`--disable-gpu` 默认开启，用于规避远程桌面/虚拟机中 WebView2 窗口空白的问题。如需恢复 GPU 加速，可在启动前设置环境变量 `LOCALDOCS_ENABLE_GPU=1`。

## 安全设计

- 本地静态服务只允许访问 `wwwroot` 内的文件，拒绝 `..` 越界和符号链接。
- 所有来自前端的相对路径和 `localdocs://` 请求都经过 `Path.GetFullPath()` 规范化。
- 路径必须严格位于 `data/docs` 内，拒绝绝对路径、`..`、非法文件名和符号链接。
- ZIP 导入拒绝绝对路径、越界条目和 Unix 符号链接。
- 文档保存先写 `.md.tmp`，Flush 后原子替换目标文件。
- 本地 HTTP 上传端点只监听回环地址，并使用随机 token 校验。

## 许可证说明

`SixLabors.ImageSharp` 的 build targets 当前在项目文件中通过 `ExcludeAssets="build"` 排除，以保持构建零警告。正式商用且需要启用许可证检查时，请配置有效的 SixLabors 许可证后移除该设置。
