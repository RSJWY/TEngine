"""构建配置存取：预设 JSON 读写 + Unity 侧 .asset 只读解析。

对 Unity 资产只做只读解析（手写迷你 UnityYAML 解析，避免 ruamel/pyyaml 依赖与
锚点流问题），写入统一走 JSON 预设，绝不直接改 .asset。
"""

from __future__ import annotations

import copy
import json
import re
from dataclasses import asdict, dataclass, field
from pathlib import Path

from . import unity_locator

PRESETS_DIR = unity_locator.REPO_ROOT / "BuildCLI" / "presets"
LAST_SESSION_PATH = PRESETS_DIR / "_last_session.json"
BATCHES_DIR = unity_locator.REPO_ROOT / "BuildCLI" / "batches"

# 安装包配置名：Windows 侧编辑脚本是 setup.<配置名>.iss（setup.iss 只是模板）
ISS_TEMPLATE_NAME = "setup.iss"
ISS_NAME_PREFIX = "setup."
ISS_EXTENSION = ".iss"
DEFAULT_ISS_CONFIG = "generated"
DEFAULT_INSTALLER_OUTPUT_ROOT = "./Releases/Installer/"


def list_iss_configs(project_dir: Path | None = None) -> list[str]:
    """列出已有安装包配置名（扫 setup.*.iss，排除模板 setup.iss）；默认配置恒在首位。"""
    root = (project_dir or unity_locator.PROJECT_DIR) / "Releases" / "Windows"
    configs: list[str] = []
    if root.is_dir():
        for path in sorted(root.glob(f"{ISS_NAME_PREFIX}*{ISS_EXTENSION}")):
            name = path.name
            if name.lower() == ISS_TEMPLATE_NAME:
                continue
            if name.lower().endswith(ISS_EXTENSION):
                name = name[: -len(ISS_EXTENSION)]
            if name.lower().startswith(ISS_NAME_PREFIX):
                name = name[len(ISS_NAME_PREFIX):]
            if name and name not in configs:
                configs.append(name)
    if DEFAULT_ISS_CONFIG not in configs:
        configs.insert(0, DEFAULT_ISS_CONFIG)
    return configs


def list_debkit_confs(project_dir: Path | None = None) -> list[str]:
    """列出 Releases/Linux/appConfigs 下可选 conf 文件名。"""
    root = (project_dir or unity_locator.PROJECT_DIR) / "Releases" / "Linux" / "appConfigs"
    if not root.is_dir():
        return []
    return sorted(p.name for p in root.glob("*.conf"))


def _project_settings_dir(project_dir: Path | None = None) -> Path:
    return (project_dir or unity_locator.PROJECT_DIR) / "Assets" / "TEngine" / "Settings"


def build_pipeline_setting_asset(project_dir: Path | None = None) -> Path:
    return _project_settings_dir(project_dir) / "BuildPipelineSetting.asset"


def update_setting_asset(project_dir: Path | None = None) -> Path:
    return _project_settings_dir(project_dir) / "UpdateSetting.asset"

# BuildTarget 枚举值（Unity 官方源码核实，2022.3 一致）：用于 .asset 中数字 → 名称
BUILD_TARGET_NAMES = {
    2: "StandaloneOSX",
    9: "iOS",
    13: "Android",
    19: "StandaloneWindows64",
    20: "WebGL",
    24: "StandaloneLinux64",
}

# YooAsset 枚举 int → 名称（值定义见内嵌包 Packages/com.tuyoogame.yooasset 源码）。
# BuildPipelineSetting.asset 中枚举一律序列化为 int，读取时映射回 CLIBridge 可解析的名字
BUILD_PIPELINE_NAMES = {
    0: "EditorSimulateBuildPipeline",
    1: "LegacyBuildPipeline",
    2: "ScriptableBuildPipeline",
    3: "RawFileBuildPipeline",
    4: "InstantAssetBuildPipeline",
    5: "ArchiveFileBuildPipeline",
}
COMPRESS_OPTION_NAMES = {0: "Uncompressed", 1: "LZMA", 2: "LZ4"}
BUNDLED_COPY_OPTION_NAMES = {
    0: "None",
    1: "ClearAndCopyAll",
    2: "ClearAndCopyByTags",
    3: "OnlyCopyAll",
    4: "OnlyCopyByTags",
}
FILE_NAME_STYLE_NAMES = {0: "HashName", 1: "BundleName", 2: "BundleName_HashName"}


@dataclass
class PackageVersionEntry:
    packageName: str = ""
    version: str = ""


@dataclass
class BuildFormState:
    """GUI 表单状态，字段名与 CLIBridge.BuildRequestDTO 一一对应。"""

    # 环境类（不入预设核心，但随预设保存）
    unityExePath: str = ""
    projectDir: str = ""
    # 日志自动清理策略：保留最近 N 次；超过 M 天的删除（满足任一即删；0 表示不限）
    logKeepCount: int = 30
    logKeepDays: int = 7
    # 动作
    action: str = "build"
    # 基础设置
    buildTarget: str = "StandaloneWindows64"
    buildPipeline: str = "ScriptableBuildPipeline"
    compressOption: str = "LZ4"
    packageVersion: str = ""
    packageVersionMode: str = "Unified"
    packageVersions: list[PackageVersionEntry] = field(default_factory=list)
    outputRoot: str = "./Releases/Bundles/"
    # 指定资源包名：空 = 构建全部启用的包
    packageName: str = ""
    # 发布整理
    enablePublishCopy: bool = False
    publishRoot: str = "./Releases/Publish/"
    cleanPublishPackageDirectory: bool = True
    # 最小包
    minimalPackage: bool = False
    retainTags: str = ""
    # 高级
    enableSharePackRule: bool = True
    enableAssetPathValidation: bool = True
    useAssetDependencyDB: bool = True
    clearBuildCache: bool = False
    verifyBuildingResult: bool = True
    buildinFileCopyOption: str = "ClearAndCopyAll"
    fileNameStyle: str = "BundleName_HashName"
    generateCatalogInOutput: bool = False
    # 热更 DLL
    buildHotFixDll: bool = True
    # Player
    buildPlayer: bool = False
    playerOutputPath: str = ""
    # 构建 Player 前清空输出目录（与 CLIBridge.BuildRequestDTO.cleanPlayerOutputDirectory 对应）
    cleanPlayerOutputDirectory: bool = True
    # InnoSetup 安装包（action=buildInstaller，或 action=build 勾选 buildInstaller 串联）
    # 安装包版本不在表单里：固定跟随 UpdateSetting 的 Version，由 Unity 侧解析
    buildInstaller: bool = False
    isccPath: str = ""
    installerAppName: str = ""
    installerAppEnglishName: str = ""
    installerPublisher: str = ""
    installerPassword: str = ""
    installerWatermark: str = ""
    # 选中的安装包配置名；编辑脚本是 Releases/Windows/setup.<配置名>.iss；空 = generated
    installerIssScript: str = ""
    # 安装包输出根目录（空 = Unity 侧历史默认目录）
    installerOutputRoot: str = DEFAULT_INSTALLER_OUTPUT_ROOT
    # 输出根目录下按 Windows/Linux 再分子目录
    installerPlatformSubfolder: bool = True
    # Linux debkit：选中的 conf 文件名（appConfigs/<name>.conf）；空 = 按包名
    debkitConfFile: str = ""
    # Linux debkit：WSL 发行版；空 = 默认发行版
    debkitDistro: str = ""
    # 修复包单包快速发布（仅 GUI 本地状态，不直接下发 CLIBridge）
    repairPackageName: str = ""
    repairPackageVersion: str = ""
    # 构建超时（分钟，0 = 不限）
    buildTimeoutMinutes: int = 0
    # 批量执行：绑定预设名（空 = 使用当前表单）；执行时 Python 侧专用，不下发 CLIBridge
    batchName: str = ""


# ============ 批量任务（有序动作队列，独立于预设） ============

# 触发域重载、不能与其他动作同进程合并的动作（与 unity_runner 分段规则一致）
DOMAIN_RELOAD_ACTIONS = {"generateAll", "switchPlatform"}


@dataclass
class BatchTask:
    """批量任务：绑定预设（可选）+ 有序动作步骤 + 失败即停。存 batches/*.json。"""

    name: str = ""
    preset: str = ""          # 绑定预设名；空 = 执行时用当前表单
    steps: list[str] = field(default_factory=list)
    stopOnFailure: bool = True

    def to_json(self) -> str:
        return json.dumps(asdict(self), ensure_ascii=False, indent=2)

    @staticmethod
    def from_json(text: str) -> BatchTask:
        data = json.loads(text)
        steps = data.get("steps") or []
        return BatchTask(
            name=str(data.get("name", "")),
            preset=str(data.get("preset", "")),
            steps=[str(s) for s in steps if isinstance(s, str) and s],
            stopOnFailure=bool(data.get("stopOnFailure", True)),
        )


def _safe_task_name(name: str) -> str:
    return re.sub(r'[\\/:*?"<>|]', "_", name.strip()) or "batch"


def save_batch(task: BatchTask) -> Path:
    BATCHES_DIR.mkdir(parents=True, exist_ok=True)
    path = BATCHES_DIR / f"{_safe_task_name(task.name)}.json"
    path.write_text(task.to_json(), encoding="utf-8")
    return path


def delete_batch(name: str) -> bool:
    path = BATCHES_DIR / f"{_safe_task_name(name)}.json"
    if path.is_file():
        try:
            path.unlink()
            return True
        except OSError:
            return False
    return False


def load_batch(name: str) -> BatchTask | None:
    path = BATCHES_DIR / f"{_safe_task_name(name)}.json"
    if not path.is_file():
        return None
    try:
        return BatchTask.from_json(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return None


def list_batches() -> list[Path]:
    if not BATCHES_DIR.is_dir():
        return []
    return sorted(p for p in BATCHES_DIR.glob("*.json") if not p.name.startswith("_"))


def resolve_batch_state(task: BatchTask, fallback: BuildFormState) -> BuildFormState:
    """批量任务的执行配置：绑定预设存在则加载预设，否则用当前表单（环境字段保留当前值）。"""
    if task.preset:
        safe_preset = re.sub(r'[\\/:*?"<>|]', "_", task.preset.strip())
        preset_path = PRESETS_DIR / f"{safe_preset}.json"
        if preset_path.is_file():
            state = load_preset(preset_path)
            if not state.unityExePath:
                state.unityExePath = fallback.unityExePath
            if not state.projectDir or not Path(state.projectDir).is_dir():
                state.projectDir = fallback.projectDir
            return state
    return fallback


# ============ Unity YAML 只读解析 ============

def _parse_unity_yaml_scalar(text: str) -> object:
    text = text.strip()
    if text.startswith('"') and text.endswith('"'):
        return text[1:-1]
    if text in ("", "null", "~"):
        return ""
    if text in ("true", "True"):
        return True
    if text in ("false", "False"):
        return False
    if re.fullmatch(r"-?\d+", text):
        return int(text)
    if re.fullmatch(r"-?\d+\.\d+(e[+-]?\d+)?", text, re.IGNORECASE):
        return float(text)
    return text


def parse_unity_asset_fields(asset_path: Path) -> dict[str, object]:
    """极简解析 Unity .asset（MonoBehaviour 单文档）顶层标量字段。"""
    if not asset_path.exists():
        return {}

    result: dict[str, object] = {}
    in_mono_behaviour = False
    try:
        lines = asset_path.read_text(encoding="utf-8").splitlines()
    except OSError:
        return {}

    for line in lines:
        stripped = line.strip()
        if stripped.startswith("MonoBehaviour:"):
            in_mono_behaviour = True
            continue
        if not in_mono_behaviour:
            continue
        if stripped.startswith("---"):  # 文档边界
            if result:  # 已收集到 MonoBehaviour 段则停止
                break
            continue
        if not stripped or stripped.startswith("#"):
            continue
        if line.startswith("  ") and not line.startswith("   ") and ":" in line:
            key, _, raw_value = line[2:].partition(":")
            if key.startswith("m_"):
                continue
            result[key.strip()] = _parse_unity_yaml_scalar(raw_value)
    return result


def load_runtime_package_names(project_dir: Path | None = None) -> list[str]:
    """从 UpdateSetting.asset 解析启用的运行时资源包名（只读）。"""
    text = _read_asset_text(update_setting_asset(project_dir))
    if not text:
        return ["DefaultPackage"]

    names: list[str] = []
    current: dict[str, object] = {}
    in_packages = False
    for line in text.splitlines():
        stripped = line.strip()
        if stripped.startswith("RuntimePackages:"):
            in_packages = True
            continue
        if in_packages:
            if line.startswith("  - "):  # 新条目
                if current.get("Enable") and current.get("PackageName"):
                    names.append(str(current["PackageName"]))
                current = {}
                kv = stripped[2:]
                if ":" in kv:
                    key, _, value = kv.partition(":")
                    current[key.strip()] = _parse_unity_yaml_scalar(value)
            elif line.startswith("    ") and ":" in stripped:
                key, _, value = stripped.partition(":")
                current[key.strip()] = _parse_unity_yaml_scalar(value)
            elif line and not line.startswith(" "):  # 回到顶层字段
                if current.get("Enable") and current.get("PackageName"):
                    names.append(str(current["PackageName"]))
                in_packages = False
    if current.get("Enable") and current.get("PackageName"):
        names.append(str(current["PackageName"]))

    if not names:
        names = ["DefaultPackage"]
    return names


def _read_asset_text(path: Path) -> str | None:
    if not path.exists():
        return None
    try:
        return path.read_text(encoding="utf-8")
    except OSError:
        return None


def load_form_from_build_pipeline_setting(project_dir: Path | None = None) -> BuildFormState | None:
    """把 Unity 打包工具窗口当前配置（BuildPipelineSetting.asset）读为表单起点。只读。"""
    fields = parse_unity_asset_fields(build_pipeline_setting_asset(project_dir))
    if not fields:
        return None

    state = BuildFormState()
    state.buildTarget = _map_build_target(fields.get("BuildTarget"))
    state.buildPipeline = _map_enum_name(fields.get("BuildPipeline"), "ScriptableBuildPipeline",
                                         BUILD_PIPELINE_NAMES, unity_locator.BUILD_PIPELINES)
    state.compressOption = _map_enum_name(fields.get("CompressOption"), "LZ4",
                                          COMPRESS_OPTION_NAMES, unity_locator.COMPRESS_OPTIONS)
    state.packageVersion = str(fields.get("PackageVersion", "") or "")
    state.packageVersionMode = "PerPackage" if fields.get("PackageVersionMode") in (1, "PerPackage") else "Unified"
    state.outputRoot = str(fields.get("OutputRoot", "") or "./Releases/Bundles/")
    state.enablePublishCopy = bool(fields.get("EnablePublishCopy", False))
    state.publishRoot = str(fields.get("PublishRoot", "") or "./Releases/Publish/")
    state.cleanPublishPackageDirectory = bool(fields.get("CleanPublishPackageDirectory", True))
    state.minimalPackage = bool(fields.get("MinimalPackage", False))
    state.retainTags = str(fields.get("RetainTags", "") or "")
    state.enableSharePackRule = bool(fields.get("EnableSharePackRule", True))
    state.enableAssetPathValidation = bool(fields.get("EnableAssetPathValidation", True))
    state.useAssetDependencyDB = bool(fields.get("UseAssetDependencyDB", True))
    state.clearBuildCache = bool(fields.get("ClearBuildCache", False))
    state.verifyBuildingResult = bool(fields.get("VerifyBuildingResult", True))
    state.buildinFileCopyOption = _map_enum_name(fields.get("BuildinFileCopyOption"), "ClearAndCopyAll",
                                                 BUNDLED_COPY_OPTION_NAMES, unity_locator.BUNDLED_COPY_OPTIONS)
    state.fileNameStyle = _map_enum_name(fields.get("FileNameStyle"), "BundleName_HashName",
                                         FILE_NAME_STYLE_NAMES, unity_locator.FILE_NAME_STYLES)
    state.generateCatalogInOutput = bool(fields.get("GenerateCatalogInOutput", False))
    state.buildHotFixDll = bool(fields.get("BuildHotFixDll", True))
    state.buildPlayer = bool(fields.get("BuildPlayer", False))
    state.playerOutputPath = str(fields.get("PlayerOutputPath", "") or "")
    state.cleanPlayerOutputDirectory = bool(fields.get("CleanPlayerOutputDirectory", True))
    state.isccPath = str(fields.get("IsccPath", "") or "")
    state.installerIssScript = str(fields.get("InstallerIssScript", "") or "")
    state.installerOutputRoot = str(fields.get("InstallerOutputRoot", "") or DEFAULT_INSTALLER_OUTPUT_ROOT)
    state.installerPlatformSubfolder = bool(fields.get("InstallerPlatformSubfolder", True))
    state.debkitConfFile = str(fields.get("DebkitConfFile", "") or "")
    state.debkitDistro = str(fields.get("DebkitWslDistro", "") or "")
    return state


def _map_build_target(value: object) -> str:
    if isinstance(value, int):
        return BUILD_TARGET_NAMES.get(value, "StandaloneWindows64")
    if isinstance(value, str) and value in unity_locator.SUPPORTED_BUILD_TARGETS:
        return value
    return "StandaloneWindows64"


def _map_enum_name(value: object, fallback: str, int_names: dict[int, str],
                   valid_names: list[str] | None = None) -> str:
    """枚举字段读取：字符串原样采用，int 查表映射为名字；结果不在 valid_names 时兜底回默认值。"""
    name = fallback
    if isinstance(value, str) and value:
        name = value
    elif isinstance(value, int) and not isinstance(value, bool) and value in int_names:
        name = int_names[value]
    if valid_names is not None and name not in valid_names:
        return fallback
    return name


# ============ 版本号读取（与 ReleaseTools.GetPackageVersionDirectories 语义一致） ============

def read_last_package_versions(build_target: str, output_root: str, project_dir: Path | None = None) -> dict[str, str]:
    """扫描 Bundles/<平台>/<包名>/ 下最新版本目录名。返回 包名→版本号。"""
    from .unity_locator import platform_dir_name

    project = project_dir or unity_locator.PROJECT_DIR
    if output_root and not Path(output_root).is_absolute():
        base = project / output_root.lstrip("./")
    else:
        base = Path(output_root or (project / "Releases/Bundles"))

    platform_root = Path(base) / platform_dir_name(build_target)
    result: dict[str, str] = {}
    if not platform_root.is_dir():
        return result

    for package_dir in platform_root.iterdir():
        if not package_dir.is_dir():
            continue
        versions: list[tuple[float, str]] = []
        for version_dir in package_dir.iterdir():
            if not version_dir.is_dir() or version_dir.name == "OutputCache":
                continue
            try:
                versions.append((version_dir.stat().st_mtime, version_dir.name))
            except OSError:
                continue
        if versions:
            versions.sort(reverse=True)
            result[package_dir.name] = versions[0][1]
    return result


def default_package_version() -> str:
    """与 BuildConfig.GetDefaultPackageVersion 一致：yyyy-MM-dd-当日分钟数。"""
    import datetime

    now = datetime.datetime.now()
    return f"{now.strftime('%Y-%m-%d')}-{now.hour * 60 + now.minute}"


# ============ 预设/会话持久化 ============

def form_to_json(state: BuildFormState) -> str:
    data = asdict(state)
    return json.dumps(data, ensure_ascii=False, indent=2)


def form_from_json(text: str) -> BuildFormState:
    data = json.loads(text)
    versions = data.pop("packageVersions", [])
    state = BuildFormState(**{k: v for k, v in data.items() if k in BuildFormState.__dataclass_fields__})
    state.packageVersions = [PackageVersionEntry(**v) for v in versions if isinstance(v, dict)]
    return state


def save_preset(name: str, state: BuildFormState) -> Path:
    PRESETS_DIR.mkdir(parents=True, exist_ok=True)
    safe = re.sub(r'[\\/:*?"<>|]', "_", name.strip()) or "preset"
    path = PRESETS_DIR / f"{safe}.json"
    path.write_text(form_to_json(state), encoding="utf-8")
    return path


def load_preset(path: Path) -> BuildFormState:
    return form_from_json(path.read_text(encoding="utf-8"))


def list_presets() -> list[Path]:
    if not PRESETS_DIR.is_dir():
        return []
    return sorted(p for p in PRESETS_DIR.glob("*.json") if not p.name.startswith("_"))


def save_last_session(state: BuildFormState) -> None:
    PRESETS_DIR.mkdir(parents=True, exist_ok=True)
    LAST_SESSION_PATH.write_text(form_to_json(state), encoding="utf-8")


def load_last_session() -> BuildFormState | None:
    if not LAST_SESSION_PATH.exists():
        return None
    try:
        return form_from_json(LAST_SESSION_PATH.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return None


def default_project_dir(state: BuildFormState | None = None) -> str:
    """表单 projectDir 的兜底值：优先表单现值，其次自动推导（BuildCLI 的上级目录）。"""
    if state and state.projectDir and Path(state.projectDir).is_dir():
        return state.projectDir
    return str(unity_locator.PROJECT_DIR)


def clone_state(state: BuildFormState) -> BuildFormState:
    return copy.deepcopy(state)
