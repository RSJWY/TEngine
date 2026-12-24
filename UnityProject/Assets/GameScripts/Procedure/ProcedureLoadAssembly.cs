using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
#if ENABLE_HYBRIDCLR
using HybridCLR;
#endif
using UnityEngine;
using TEngine;
using System.Reflection;
using YooAsset;
using Cysharp.Threading.Tasks;

namespace Procedure
{
    /// <summary>
    /// 流程加载器 - 代码初始化
    /// </summary>
    public class ProcedureLoadAssembly : ProcedureBase
    {
        private bool _enableAddressable = true;
        private string _assemblyPackageName;
        public override bool UseNativeDialog => true;
        private int _loadAssetCount;
        private int _loadMetadataAssetCount;
        private int _failureAssetCount;
        private int _failureMetadataAssetCount;
        private bool _loadAssemblyComplete;
        private bool _loadMetadataAssemblyComplete;
        private bool _loadAssemblyWait;
        private bool _loadMetadataAssemblyWait;
        private Assembly _mainLogicAssembly;
        private List<Assembly> _hotfixAssemblyList;
        private List<string> _hotUpdateAssemblyNames;
        private IFsm<IProcedureModule> _procedureOwner;
        private UpdateSetting _setting;
        private readonly Dictionary<string, byte[]> _pdbBytesCache = new Dictionary<string, byte[]>();

        protected override void OnInit(IFsm<IProcedureModule> procedureOwner)
        {
            base.OnInit(procedureOwner);
            _setting = Settings.UpdateSetting;
            _assemblyPackageName = _setting.GetAssemblyPackageName();
        }

        protected override void OnEnter(IFsm<IProcedureModule> procedureOwner)
        {
            base.OnEnter(procedureOwner);
            Log.Debug($"HybridCLR ProcedureLoadAssembly OnEnter, package: {_assemblyPackageName}");
            _procedureOwner = procedureOwner;
            LoadAssembly().Forget();
        }

        private async UniTaskVoid LoadAssembly()
        {
            _loadAssemblyComplete = false;
            _hotfixAssemblyList = new List<Assembly>();
            _hotUpdateAssemblyNames = HotUpdateAssemblyManifest.Normalize(_setting.HotUpdateAssemblies);

            if (_setting.Enable)
            {
                _hotUpdateAssemblyNames = await GetHotUpdateAssemblyNamesAsync();
            }

            if (_setting.Enable)
            {
#if !UNITY_EDITOR
                _loadMetadataAssemblyComplete = false;
                LoadMetadataForAOTAssembly();
#else
                _loadMetadataAssemblyComplete = true;
#endif
            }
            else
            {
                _loadMetadataAssemblyComplete = true;
            }

            if (!_setting.Enable || _resourceModule.PlayMode == EPlayMode.EditorSimulateMode)
            {
                _mainLogicAssembly = GetMainLogicAssembly();
            }
            else
            {
                if (_setting.Enable)
                {
                    // 先加载 pdb 并缓存（仅 dev 模式且 pdb 开关开启时；pdb 缺失时静默回退）。
                    // 必须先于 dll 循环：dll 在 LoadAssetSuccess 中立即 Assembly.Load，需要 pdb 字节已就位。
                    if (_setting.WillGeneratePdb)
                    {
                        foreach (string hotUpdateDllName in _hotUpdateAssemblyNames)
                        {
                            string pdbAssetName = Path.GetFileNameWithoutExtension(hotUpdateDllName) + ".pdb";
                            Log.Debug($"LoadAsset (pdb): [ {pdbAssetName} ] from package [ {_assemblyPackageName} ]");
                            _loadAssetCount++;
                            if (IsArchivePackage)
                            {
                                var result = await _resourceModule.LoadAssetAsync<RawFileObject>(pdbAssetName, default, _assemblyPackageName);
                                LoadAssetSuccess(result, pdbAssetName);
                            }
                            else
                            {
                                var result = await _resourceModule.LoadAssetAsync<TextAsset>(pdbAssetName, default, _assemblyPackageName);
                                LoadAssetSuccess(result, pdbAssetName);
                            }
                        }
                    }

#if ENABLE_OBFUZ && !UNITY_EDITOR
                    // 动态密钥必须在 Assembly.Load 热更 DLL 前初始化！
                    // 此时 YooAsset 已初始化（ProcedureInitResources 已完成），可加载热更密钥资源。
                    // 密钥文件位于 Assets/AssetRaw/DLL/Obfuz/，与热更 DLL 同包。
                    if (!await ObfuzRuntimeInitializer.SetUpDynamicSecretKeyAsync(_assemblyPackageName))
                    {
                        // 动态密钥加载失败：UI 已在 ProcedureLaunch 初始化，直接弹窗报告并退出。
                        // 不继续 Assembly.Load——无密钥下加载混淆 DLL 会触发类型初始化异常。
                        ObfuzRuntimeInitializer.CheckFailureAndReport();
                        _loadAssemblyComplete = true;
                        _loadAssemblyWait = true;
                        return;
                    }
#endif

                    // 加载热更 dll
                    foreach (string hotUpdateDllName in _hotUpdateAssemblyNames)
                    {
                        var assetLocation = hotUpdateDllName;
                        if (!_enableAddressable)
                        {
                            assetLocation = Utility.Path.GetRegularPath(
                                Path.Combine(
                                    "Assets",
                                    _setting.AssemblyTextAssetPath,
                                    $"{hotUpdateDllName}{_setting.AssemblyTextAssetExtension}"));
                        }

                        Log.Debug($"LoadAsset: [ {assetLocation} ] from package [ {_assemblyPackageName} ]");
                        _loadAssetCount++;
                        if (IsArchivePackage)
                        {
                            var result = await _resourceModule.LoadAssetAsync<RawFileObject>(assetLocation, default, _assemblyPackageName);
                            LoadAssetSuccess(result, assetLocation);
                        }
                        else
                        {
                            var result = await _resourceModule.LoadAssetAsync<TextAsset>(assetLocation, default, _assemblyPackageName);
                            LoadAssetSuccess(result, assetLocation);
                        }
                    }

                    _loadAssemblyWait = true;
                }
                else
                {
                    _mainLogicAssembly = GetMainLogicAssembly();
                }
            }

            if (_loadAssetCount == 0)
            {
                _loadAssemblyComplete = true;
            }
        }

        protected override void OnUpdate(IFsm<IProcedureModule> procedureOwner, float elapseSeconds, float realElapseSeconds)
        {
            base.OnUpdate(procedureOwner, elapseSeconds, realElapseSeconds);
            if (!_loadAssemblyComplete)
            {
                return;
            }
            if (!_loadMetadataAssemblyComplete)
            {
                return;
            }
            AllAssemblyLoadComplete();
        }

        private void AllAssemblyLoadComplete()
        {
            ChangeState<ProcedureStartGame>(_procedureOwner);
#if UNITY_EDITOR
            _mainLogicAssembly = GetMainLogicAssembly();
#endif
            if (_mainLogicAssembly == null)
            {
                Log.Fatal($"Main logic assembly missing. Please check 'ENABLE_HYBRIDCLR' is defined in Player Settings And check the file of {_setting.LogicMainDllName}.bytes is exits.");
                return;
            }

            var appType = _mainLogicAssembly.GetType("GameApp");
            if (appType == null)
            {
                Log.Fatal("Main logic type 'GameMain' missing.");
                return;
            }
            var entryMethod = appType.GetMethod("Entrance");
            if (entryMethod == null)
            {
                Log.Fatal("Main logic entry method 'Entrance' missing.");
                return;
            }
            object[] objects = new object[] { new object[] { _hotfixAssemblyList } };
            entryMethod.Invoke(appType, objects);
        }

        private Assembly GetMainLogicAssembly()
        {
            _hotfixAssemblyList.Clear();
            Assembly mainLogicAssembly = null;
            string mainLogicAssemblyName = Path.GetFileNameWithoutExtension(_setting.LogicMainDllName);
            var hotUpdateAssemblies = new Dictionary<string, Assembly>(StringComparer.Ordinal);
            var requestedHotUpdateAssemblyNames = new HashSet<string>(
                _hotUpdateAssemblyNames.Select(Path.GetFileNameWithoutExtension), StringComparer.Ordinal);

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string assemblyName = assembly.GetName().Name;
                if (string.Equals(mainLogicAssemblyName, assemblyName, StringComparison.Ordinal))
                {
                    mainLogicAssembly = assembly;
                }

                if (requestedHotUpdateAssemblyNames.Contains(assemblyName) && !hotUpdateAssemblies.ContainsKey(assemblyName))
                {
                    hotUpdateAssemblies.Add(assemblyName, assembly);
                }
            }

            // AppDomain 返回顺序不稳定；按清单顺序组装与运行时实际加载一致的列表。
            foreach (string hotUpdateDllName in _hotUpdateAssemblyNames)
            {
                string assemblyName = Path.GetFileNameWithoutExtension(hotUpdateDllName);
                if (hotUpdateAssemblies.TryGetValue(assemblyName, out Assembly assembly))
                {
                    _hotfixAssemblyList.Add(assembly);
                }
            }

            return mainLogicAssembly;
        }

        private async UniTask<List<string>> GetHotUpdateAssemblyNamesAsync()
        {
            List<string> configuredAssemblies = HotUpdateAssemblyManifest.Normalize(_setting.HotUpdateAssemblies);
            string manifestLocation = Path.GetFileNameWithoutExtension(HotUpdateAssemblyManifest.ManifestJsonAssetName);
            if (!_enableAddressable)
            {
                manifestLocation = Utility.Path.GetRegularPath(Path.Combine(
                    "Assets",
                    _setting.AssemblyTextAssetPath,
                    _setting.HotUpdateAssemblySubPath,
                    HotUpdateAssemblyManifest.ManifestJsonAssetName));
            }

            UnityEngine.Object manifestAsset = null;
            byte[] jsonBytes = null;
            try
            {
                if (!_resourceModule.CheckLocationValid(manifestLocation, _assemblyPackageName))
                {
                    Log.Warning($"[HotUpdateManifest] 清单不存在，回退 UpdateSetting.HotUpdateAssemblies。Location:{manifestLocation}, Package:{_assemblyPackageName}");
                    return configuredAssemblies;
                }

                if (IsArchivePackage)
                {
                    var rawFile = await _resourceModule.LoadAssetAsync<RawFileObject>(manifestLocation, default, _assemblyPackageName);
                    manifestAsset = rawFile;
                    jsonBytes = rawFile?.GetBytes();
                }
                else
                {
                    var textAsset = await _resourceModule.LoadAssetAsync<TextAsset>(manifestLocation, default, _assemblyPackageName);
                    manifestAsset = textAsset;
                    jsonBytes = textAsset?.bytes;
                }
            }
            catch (Exception e)
            {
                Log.Warning($"[HotUpdateManifest] 清单加载失败，回退 UpdateSetting.HotUpdateAssemblies。Location:{manifestLocation}, Error:{e.Message}");
                return configuredAssemblies;
            }
            finally
            {
                if (manifestAsset != null)
                {
                    _resourceModule.UnloadAsset(manifestAsset);
                }
            }

            List<string> manifestAssemblies = HotUpdateAssemblyManifest.FromJsonBytes(jsonBytes);
            var configuredSet = new HashSet<string>(configuredAssemblies, StringComparer.Ordinal);
            if (manifestAssemblies.Count == 0 ||
                manifestAssemblies.Count != configuredAssemblies.Count ||
                !configuredSet.SetEquals(manifestAssemblies))
            {
                Log.Warning($"[HotUpdateManifest] 清单与 UpdateSetting.HotUpdateAssemblies 不匹配，回退设置列表。Manifest:[{string.Join(", ", manifestAssemblies)}], Setting:[{string.Join(", ", configuredAssemblies)}]");
                return configuredAssemblies;
            }

            Log.Debug($"[HotUpdateManifest] 使用依赖顺序加载热更程序集。Count:{manifestAssemblies.Count}, List:{string.Join(", ", manifestAssemblies)}");
            return manifestAssemblies;
        }

        private bool IsArchivePackage => _setting.GetRuntimePackage(_assemblyPackageName)?.BuildPipeline == RuntimePackageBuildPipeline.ArchiveFileBuildPipeline;

        private void LoadAssetSuccess(UnityEngine.Object asset, string assetLocation)
        {
            _loadAssetCount--;
            if (asset == null)
            {
                Log.Warning("Load Assembly failed.");
                return;
            }

            var assetName = Path.GetFileName(assetLocation);
            var rawFile = asset as RawFileObject;
            var textAsset = asset as TextAsset;
            var assetBytes = rawFile != null ? rawFile.GetBytes() : textAsset?.bytes;
            Log.Debug($"LoadAssetSuccess, assetName: [ {assetName} ], package: [ {_assemblyPackageName} ]");

            try
            {
                // 判断是 pdb 还是 dll
                if (assetName.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                {
                    // 缓存 pdb 字节流（key = assembly 名，如 "GameLogic"）
                    string assemblyName = Path.GetFileNameWithoutExtension(assetName);
                    if (!_pdbBytesCache.ContainsKey(assemblyName))
                    {
                        _pdbBytesCache[assemblyName] = assetBytes;
                        Log.Debug($"PDB cached: [ {assemblyName} ]");
                    }
                    _resourceModule.UnloadAsset(asset);
                    return;
                }

                // 加载 dll（尝试带 pdb）
                string dllName = Path.GetFileNameWithoutExtension(assetName);
                byte[] dllBytes = assetBytes;
                byte[] pdbBytes = _pdbBytesCache.ContainsKey(dllName) ? _pdbBytesCache[dllName] : null;

                Assembly assembly = pdbBytes != null
                    ? Assembly.Load(dllBytes, pdbBytes)  // 带 pdb 加载
                    : Assembly.Load(dllBytes);           // 无 pdb 时回退单参数

                if (string.Compare(_setting.LogicMainDllName, assetName, StringComparison.Ordinal) == 0)
                {
                    _mainLogicAssembly = assembly;
                }
                _hotfixAssemblyList.Add(assembly);
                Log.Debug($"Assembly [ {assembly.GetName().Name} ] loaded{(pdbBytes != null ? " with PDB" : "")}");
            }
            catch (Exception e)
            {
                _failureAssetCount++;
                Log.Fatal(e);
                throw;
            }
            finally
            {
                _loadAssemblyComplete = _loadAssemblyWait && 0 == _loadAssetCount;
            }
            _resourceModule.UnloadAsset(asset);
        }

        private async UniTaskVoid LoadMetadataForAOTAssembly()
        {
            Log.Debug($"[AOTMetadata] 开始准备加载AOT补充元数据。Package:{_assemblyPackageName}, Addressable:{_enableAddressable}, AssetPath:{_setting.AssemblyTextAssetPath}, Extension:{_setting.AssemblyTextAssetExtension}");
            var aotMetaAssemblies = await GetAOTMetaAssembliesAsync();
            if (aotMetaAssemblies.Count == 0)
            {
                Log.Warning("[AOTMetadata] AOT补充元数据列表为空，跳过加载。");
                _loadMetadataAssemblyComplete = true;
                return;
            }

            Log.Debug($"[AOTMetadata] 最终运行时AOT补充元数据加载列表，Count:{aotMetaAssemblies.Count}, List:{string.Join(", ", aotMetaAssemblies)}");
            _loadMetadataAssemblyWait = true;
            foreach (string aotDllName in aotMetaAssemblies)
            {
                var assetLocation = aotDllName;
                if (!_enableAddressable)
                {
                    assetLocation = Utility.Path.GetRegularPath(
                        Path.Combine(
                            "Assets",
                            _setting.AssemblyTextAssetPath,
                            $"{aotDllName}{_setting.AssemblyTextAssetExtension}"));
                }

                Log.Debug($"[AOTMetadata] 请求加载AOT元数据资源。Dll:{aotDllName}, Location:{assetLocation}, Package:{_assemblyPackageName}");
                _loadMetadataAssetCount++;
                if (IsArchivePackage)
                {
                    _resourceModule.LoadAsset<RawFileObject>(assetLocation,
                        asset => LoadMetadataAssetSuccess(asset, assetLocation), _assemblyPackageName);
                }
                else
                {
                    _resourceModule.LoadAsset<TextAsset>(assetLocation,
                        asset => LoadMetadataAssetSuccess(asset, assetLocation), _assemblyPackageName);
                }
            }
        }

        private async UniTask<List<string>> GetAOTMetaAssembliesAsync()
        {
            // 统一从 .json.bytes 加载 manifest：归档管线用 RawFileObject.GetBytes，非归档管线用 TextAsset.bytes。
            // 两种管线反序列化路径相同，仅资产类型不同。
            // 可寻址地址与收集器 AddressByFileName 一致：仅去掉最后一段扩展名 → "AOTMetadataManifest.json"。
            var manifestLocation = Path.GetFileNameWithoutExtension(AOTMetadataManifest.ManifestJsonAssetName);
            var isArchivePackage = _setting.GetRuntimePackage(_assemblyPackageName)?.BuildPipeline == RuntimePackageBuildPipeline.ArchiveFileBuildPipeline;
            if (!_enableAddressable)
            {
                manifestLocation = Utility.Path.GetRegularPath(
                    Path.Combine("Assets", _setting.AssemblyTextAssetPath, _setting.AOTAssemblySubPath, AOTMetadataManifest.ManifestJsonAssetName));
            }

            Log.Debug($"[AOTMetadata] 查找运行时 AOTMetadataManifest JSON。Location:{manifestLocation}, Package:{_assemblyPackageName}, Archive:{isArchivePackage}");
            if (_resourceModule.CheckLocationValid(manifestLocation, _assemblyPackageName))
            {
                Log.Debug($"[AOTMetadata] AOTMetadataManifest JSON location 有效，开始加载。Location:{manifestLocation}, Package:{_assemblyPackageName}");
                byte[] jsonBytes = null;
                if (isArchivePackage)
                {
                    var rawFile = await _resourceModule.LoadAssetAsync<RawFileObject>(manifestLocation, default, _assemblyPackageName);
                    jsonBytes = rawFile?.GetBytes();
                    if (rawFile != null) _resourceModule.UnloadAsset(rawFile);
                }
                else
                {
                    var textAsset = await _resourceModule.LoadAssetAsync<TextAsset>(manifestLocation, default, _assemblyPackageName);
                    jsonBytes = textAsset?.bytes;
                    if (textAsset != null) _resourceModule.UnloadAsset(textAsset);
                }

                if (jsonBytes != null && jsonBytes.Length > 0)
                {
                    var assemblies = AOTMetadataManifest.FromJsonBytes(jsonBytes)
                        .Where(assembly => !string.IsNullOrWhiteSpace(assembly))
                        .Distinct(StringComparer.Ordinal)
                        .ToList();
                    Log.Debug($"[AOTMetadata] 使用 AOTMetadataManifest JSON 列表。Location:{manifestLocation}, Count:{assemblies.Count}, List:{string.Join(", ", assemblies)}");
                    return assemblies;
                }

                Log.Warning($"[AOTMetadata] AOTMetadataManifest JSON 已加载但字节为空，回退 UpdateSetting.AOTMetaAssemblies。Location:{manifestLocation}");
            }
            else
            {
                Log.Warning($"[AOTMetadata] AOTMetadataManifest JSON location 无效，回退 UpdateSetting.AOTMetaAssemblies。Location:{manifestLocation}, Package:{_assemblyPackageName}");
            }

            var fallbackAssemblies = _setting.AOTMetaAssemblies
                .Where(assembly => !string.IsNullOrWhiteSpace(assembly))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            Log.Debug($"[AOTMetadata] 使用 UpdateSetting.AOTMetaAssemblies 回退列表，Count:{fallbackAssemblies.Count}, List:{string.Join(", ", fallbackAssemblies)}");
            return fallbackAssemblies;
        }

        private void LoadMetadataAssetSuccess(UnityEngine.Object asset, string assetLocation)
        {
            _loadMetadataAssetCount--;
            if (asset == null)
            {
                Log.Warning("[AOTMetadata] AOT元数据资源加载失败，TextAsset为空。");
                _loadMetadataAssemblyComplete = _loadMetadataAssemblyWait && 0 == _loadMetadataAssetCount;
                return;
            }

            string assetName = Path.GetFileName(assetLocation);
            var rawFile = asset as RawFileObject;
            var textAsset = asset as TextAsset;
            byte[] assetBytes = rawFile != null ? rawFile.GetBytes() : textAsset?.bytes;
            Log.Debug($"[AOTMetadata] AOT元数据资源加载成功。Asset:{assetName}, Package:{_assemblyPackageName}, Size:{assetBytes?.Length ?? 0} bytes, Remaining:{_loadMetadataAssetCount}");
            try
            {
                byte[] dllBytes = assetBytes;
#if ENABLE_HYBRIDCLR
                HomologousImageMode mode = HomologousImageMode.SuperSet;
                LoadImageErrorCode err = (LoadImageErrorCode)HybridCLR.RuntimeApi.LoadMetadataForAOTAssembly(dllBytes, mode);
                Log.Warning($"[AOTMetadata] HybridCLR LoadMetadataForAOTAssembly 完成。Asset:{assetName}, Mode:{mode}, Ret:{err}");
#endif
            }
            catch (Exception e)
            {
                _failureMetadataAssetCount++;
                Log.Fatal(e.Message);
                throw;
            }
            finally
            {
                _loadMetadataAssemblyComplete = _loadMetadataAssemblyWait && 0 == _loadMetadataAssetCount;
                _resourceModule.UnloadAsset(asset);
            }
        }
    }

    /// <summary>
    /// 热更程序集运行时清单。列表顺序即 Assembly.Load 顺序；编辑器侧按程序集引用关系生成。
    /// </summary>
    [Serializable]
    public sealed class HotUpdateAssemblyManifest
    {
        public const string ManifestJsonAssetName = "HotUpdateAssemblyManifest.json.bytes";

        public List<string> HotUpdateAssemblies = new List<string>();

        public string ToJson()
        {
            return JsonUtility.ToJson(new SerializedData
            {
                HotUpdateAssemblies = Normalize(HotUpdateAssemblies),
            }, true);
        }

        public static List<string> FromJsonBytes(byte[] jsonBytes)
        {
            if (jsonBytes == null || jsonBytes.Length == 0)
            {
                return new List<string>();
            }

            try
            {
                string json = System.Text.Encoding.UTF8.GetString(jsonBytes);
                var data = JsonUtility.FromJson<SerializedData>(json);
                return Normalize(data?.HotUpdateAssemblies);
            }
            catch (Exception e)
            {
                Debug.LogError($"[HotUpdateManifest] 解析 JSON 失败：{e.Message}");
                return new List<string>();
            }
        }

        public static List<string> Normalize(IEnumerable<string> assemblies)
        {
            if (assemblies == null)
            {
                return new List<string>();
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<string>();
            foreach (string assembly in assemblies)
            {
                if (string.IsNullOrWhiteSpace(assembly))
                {
                    continue;
                }

                string normalizedAssembly = assembly.Trim();
                if (seen.Add(normalizedAssembly))
                {
                    result.Add(normalizedAssembly);
                }
            }

            return result;
        }

        [Serializable]
        private sealed class SerializedData
        {
            public List<string> HotUpdateAssemblies = new List<string>();
        }
    }
}
