# Unity Blender MCP

> **无需手动打开 Blender！** 让 AI 直接连接 Unity 工程的统一 MCP，在后台静默驱动无头（Headless）Blender 建模、材质烘焙、骨骼绑定与动画制作，并将 **Unity 校准后的 `.fbx`、管线原生材质与贴图、Prefab、Animator 动画状态机**一键直出到 Unity 工程即插即用。

[![Unity](https://img.shields.io/badge/Unity-2022.3%20LTS%20%7C%20Unity%206-black?logo=unity)](https://unity.com/)
[![Blender](https://img.shields.io/badge/Blender-3.6%20LTS%20%7C%204.x-orange?logo=blender)](https://www.blender.org/)
[![MCP](https://img.shields.io/badge/Protocol-MCP%202024--11--05%20%2F%202025--03--26-blue)](https://modelcontextprotocol.io/)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

---

## 核心特性

- **一体化单入口 MCP（免开 Blender）**：AI 只需连接目标 Unity 工程的 MCP。插件会自动定位本机 Blender，并在后台以 `--background` 无头模式静默拉起常驻建模守护进程（退出 Unity 自动回收，无残留进程；需要微调时也支持一键弹窗打开 Blender GUI）。
- **多 Unity 工程自动发现与切换**：每个打开的 Unity 工程自动分配独立端口并注册到 `~/.unity-blender-mcp/projects.json`。你可以直接对 AI 说「连接 `MyGame` 工程的建模 MCP」，AI 即可无缝切换目标工程。
- **全渲染管线自动适配（Built-in / URP / HDRP）**：零外部依赖自动识别当前 Unity 工程的渲染管线，自动生成对应 Shader（`Standard` / `Universal Render Pipeline/Lit` / `HDRP/Lit` 或自定义 Shader）材质球，支持 Opaque / Cutout / Transparent、双面渲染与 HDR 自发光。
- **物理正确的 PBR 贴图通道自动打包**：
  - 自动将法线贴图设为 `TextureImporterType.NormalMap`；
  - 自动将 Blender 的 `Metallic` + `Roughness`（反转成 `Smoothness = 1 - Roughness`）+ `AO` 打包为 Unity 原生 `_MetallicSmoothness.png`（Built-in / URP）或 `_MaskMap.png`（HDRP）；
  - 程序化 Blender 节点材质支持后台 Cycles CPU 自动烘焙成 PNG 贴图。
- **FBX 自动配置与 Animator 动画状态机一键搭建**：
  - 导出即采用 Unity 坐标系（`-Z` Forward, `Y` Up）与 1:1 米制缩放；
  - 自动推断 Rig 类型（`None` / `Generic` / `Humanoid`）、自动重映射材质槽位、自动识别 `Idle/Walk/Run/Loop` 等循环动画；
  - 含有动画片段时，自动创建 `.controller` 状态机（自动串联 `Idle <-> Walk <-> Run` 的 `Speed` 过渡与 `Attack/Jump/Hit/Die` 等 `AnyState` Trigger），同时暴露细粒度 MCP 工具供 AI 自由定制任意状态机与 Shader 参数。
- **零外部包依赖**：Unity 端不依赖 Newtonsoft.Json 或 URP/HDRP 硬引用；Python `stdio` 桥接脚本仅使用 Python 3 标准库，无需 `pip install`。

---

## 整体架构

```mermaid
flowchart LR
    AI["AI 客户端 (Antigravity / Claude / Cursor / Windsurf)"]
    Bridge["可选: Python~/mcp_server.py (stdio 多工程路由)"]
    Unity["Unity Editor 插件 (McpHttpServer :184xx)"]
    Blender["后台无头 Blender 守护进程 (--background :188xx)"]
    Pipeline["Unity 自动装配流水线\n(Pipeline检测 -> 贴图打包 -> 材质 -> FBX -> Animator -> Prefab -> 场景)"]

    AI -- "Streamable HTTP (/mcp)" --> Unity
    AI -- "stdio JSON-RPC" --> Bridge --> Unity
    Unity -- "线程安全 bpy RPC" --> Blender
    Blender -- "Unity校准 .fbx + 贴图 + PBR/动画清单" --> Pipeline
    Pipeline --> Unity
```

---

## 快速安装

### 前置要求
- **Unity**：`2022.3 LTS` 或 `Unity 6`（Built-in / URP / HDRP 均支持）
- **Blender**：`3.6 LTS` 或 `4.x`（安装在本机即可，**无需手动打开**）
- **Python 3.8+**（仅使用 `stdio` 多工程桥接模式时需要；直连 Streamable HTTP 甚至不需要外部 Python）

### 方式一：通过 Unity Package Manager (Git URL) 安装（推荐）
1. 在 Unity 中打开 `Window > Package Manager`
2. 点击左上角 `+` -> **Add package from git URL...**
3. 输入：
   ```text
   https://github.com/StarrDream/unity-blender-mcp.git
   ```
4. 安装完成后打开菜单 **`Window > Unity Blender MCP`**。

### 方式二：手动添加到 `Packages/manifest.json`
```json
{
  "dependencies": {
    "com.starrdream.unity-blender-mcp": "https://github.com/StarrDream/unity-blender-mcp.git"
  }
}
```

---

## 连接你的 AI 客户端

打开 Unity 菜单 **`Window > Unity Blender MCP`**，插件会自动启动本地 MCP 服务，并提供三种一键配置按钮：

### 模式 A：直连单个 Unity 工程（Streamable HTTP，推荐）
点击窗口中的 **`Copy Streamable HTTP Config`** 或 **`Write .mcp.json to Unity Project Root`**：
```json
{
  "mcpServers": {
    "unity-blender-mygame": {
      "url": "http://127.0.0.1:18420/mcp"
    }
  }
}
```

### 模式 B：全局多工程动态切换（Python stdio 桥接）
点击 **`Copy Stdio Bridge Config`**（或去掉 `--project` 参数以启用全局多工程自由切换）：
```json
{
  "mcpServers": {
    "unity-blender-mcp": {
      "command": "python",
      "args": [
        "<你的Unity工程>/Library/PackageCache/com.starrdream.unity-blender-mcp@.../Python~/mcp_server.py"
      ]
    }
  }
}
```
配置后即可直接在对话中让 AI 调用 `unity_list_projects` / `unity_select_project` 切换到任意正在运行的 Unity 工程！

---

## 对话示例

> 「连接 `FantasyRPG` 工程的建模 MCP。帮我建一把带发光符文和挥砍/待机动画的科幻能量剑，直接导出到 Unity 里用。」

AI 会自动完成以下步骤（全程无需你打开 Blender）：
1. `unity_get_project_info` — 读取 Unity 版本、当前渲染管线（如 URP）与默认输出目录；
2. `blender_reset_scene` + `blender_execute_python` — 在后台无头 Blender 中创建剑身、护手、发光符文槽、展开 UV、配置 PBR 材质与 `Idle` / `Slash` 动画；
3. `export_to_unity` — 导出校准后的 `.fbx` 与贴图到 `Assets/GeneratedModels/SciFiEnergySword/`，Unity 自动打包法线与金属光滑度贴图、生成 URP Lit 材质、配置 FBX 动画循环、搭建 `SciFiEnergySword.controller` 动画状态机、生成 `SciFiEnergySword.prefab` 并放置到当前场景中！

---

## 内置 MCP 工具清单（共 18 个）

| 分类 | 工具名 | 说明 |
| :--- | :--- | :--- |
| **多工程路由** (`stdio`) | `unity_list_projects` | 列出所有在线/已注册的 Unity 工程及其管线与端口 |
| | `unity_select_project` | 按工程名、路径或端口动态切换当前目标 Unity 工程 |
| **工程与状态** | `unity_get_project_info` | 获取 Unity 版本、渲染管线、场景路径、Blender 状态 |
| | `blender_status` | 查看/启动/重启/停止后台无头 Blender，或一键用 Blender GUI 打开当前模型 |
| **无头 Blender 建模** | `blender_reset_scene` | 清空场景或加载已有 `.blend` 文件 |
| | `blender_get_scene_info` | 获取模型层级、面数、UV、材质、骨骼、动画片段与米制包围盒 |
| | `blender_execute_python` | 在 Blender 主线程安全执行任意 `bpy`/`bmesh`/`mathutils` 建模与绑定脚本 |
| | `blender_create_primitive` | 创建基础几何体并附加修改器、平滑着色与自动 UV |
| | `blender_create_material` | 创建 PBR Principled BSDF 材质并赋予模型 |
| | `blender_bake_textures` | 无头 Cycles CPU 烘焙程序化贴图（Albedo/Roughness/Normal/AO/Emission） |
| | `blender_create_animation_action` | 创建物体或骨骼关键帧动画 Action（导出为 Unity AnimationClip） |
| | `blender_render_preview` | 无头渲染 Cycles 预览图供视觉确认 |
| **一键直出 Unity** | `export_to_unity` | 一键完成 FBX 导出 -> 管线材质与贴图打包 -> FBX 配置 -> Animator 状态机 -> Prefab -> 场景摆放 |
| **Unity 细粒度控制** | `unity_configure_material` | 精细调整任意 Unity 材质与自定义 Shader 属性 |
| | `unity_configure_animator` | 按自定义参数、状态与过渡条件创建/改写 AnimatorController 状态机 |
| | `unity_spawn_prefab` | 将 Prefab 或 FBX 实例化到当前场景 |
| | `unity_list_assets` | 检索工程内模型、材质、Shader、Prefab 与状态机资产 |
| | `unity_refresh_assets` | 刷新 Unity AssetDatabase |

---

## 目录结构

```text
unity-blender-mcp/
├── package.json                     # 标准 Unity UPM 包清单
├── Editor/
│   ├── UnityBlenderMcp.Editor.asmdef
│   ├── Config/                      # 工程配置与多工程全局注册表 (~/.unity-blender-mcp/projects.json)
│   ├── Blender/                     # Blender 跨平台自动定位与无头后台进程管理
│   ├── Pipeline/                    # 管线检测、贴图打包、材质构建、FBX配置、Animator状态机、Prefab装配
│   ├── Server/                      # 零依赖 JSON 解析、主线程调度器、MCP 工具注册表与内嵌 HTTP 服务
│   └── UI/                          # Window > Unity Blender MCP 可视化控制面板
├── Python~/
│   ├── blender_daemon.py            # 无头 Blender 主线程安全 RPC 守护进程
│   ├── blender_helpers.py           # 兼容 Blender 3.6/4.x 的建模、烘焙、动画与 Unity FBX 导出库
│   └── mcp_server.py                # 零依赖 Python stdio MCP 多工程桥接服务
└── Tests~/
    └── test_mcp_server.py           # Python 自动化协议与多工程路由测试
```

---

## 运行测试

```bash
python -m unittest discover -s Tests~ -v
```

## License

MIT License — see [LICENSE](LICENSE).
