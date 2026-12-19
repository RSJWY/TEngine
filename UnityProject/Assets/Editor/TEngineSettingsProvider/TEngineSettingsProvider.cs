using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Procedure;
using TEngine;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;

public static class TEngineSettingsProvider  
{  
    [MenuItem("TEngine/Settings/TEngine UpdateSettings", priority = -1)]
    public static void OpenSettings() => SettingsService.OpenProjectSettings("Project/TEngine/UpdateSettings");
    
    private const string SettingsPath = "Project/TEngine/UpdateSettings";  

    [SettingsProvider]  
    public static SettingsProvider CreateMySettingsProvider()  
    {  
        return new SettingsProvider(SettingsPath, SettingsScope.Project)  
        {  
            label = "TEngine/UpdateSettings",  
            guiHandler = (searchContext) =>
            {
                DrawHybridCLRSettings();
                var settings = Settings.UpdateSetting;  
                var serializedObject = new SerializedObject(settings);  

                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(serializedObject.FindProperty("projectName"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("version"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("HotUpdateAssemblies"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("AOTMetaAssemblies"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("LogicMainDllName"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("AssemblyTextAssetExtension"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("AssemblyTextAssetPath"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("UpdateStyle"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("ResDownLoadPath"));  
                EditorGUILayout.PropertyField(serializedObject.FindProperty("FallbackResDownLoadPath"));  
                bool settingsChanged = serializedObject.ApplyModifiedProperties();

                // projectName / version 以 UpdateSetting 为数据源，改动后同步到 ProjectSettings（PlayerSettings）
                if (EditorGUI.EndChangeCheck() || settingsChanged)
                {
                    TEngine.Editor.UpdateSettingEditor.SyncProjectInfoToPlayerSettings(settings);
                    HotUpdateAssemblyManifestBuilder.ScheduleSync();
                }
            },  
            keywords = new[] { "TEngine", "Settings", "Custom" }  
        };  
    }

    private static void DrawHybridCLRSettings()
    {
        EditorGUILayout.BeginVertical("HelpBox");
        {
            EditorGUILayout.LabelField(new GUIContent("HybridCLR 设置", "启用或禁用热更新功能"), EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            {
                var originalColor = GUI.color;

                // 启用按钮
                GUI.color = new Color(0.2f, 0.8f, 0.3f, 1f);
                if (GUILayout.Button(new GUIContent("启用 HybridCLR", "启用热更新功能"),
                        GUILayout.Height(30)))
                {
                    if (EditorUtility.DisplayDialog("启用 HybridCLR", "确定要启用 HybridCLR 热更新功能吗？", "确定", "取消"))
                    {
                        BuildDLLCommand.EnableHybridCLR();
                        Debug.Log("HybridCLR 已启用");
                    }
                }

                // 禁用按钮
                GUI.color = new Color(1f, 0.4f, 0.3f, 1f);
                if (GUILayout.Button(new GUIContent("禁用 HybridCLR", "禁用热更新功能"),
                        GUILayout.Height(30)))
                {
                    if (EditorUtility.DisplayDialog("禁用 HybridCLR", "确定要禁用 HybridCLR 热更新功能吗？", "确定", "取消"))
                    {
                        BuildDLLCommand.DisableHybridCLR();
                        Debug.Log("HybridCLR 已禁用");
                    }
                }

                GUI.color = originalColor;
            }
            EditorGUILayout.EndHorizontal();

            // 状态显示
            bool isHybridCLREnabled =
#if ENABLE_HYBRIDCLR
                true;
#else
                false;
#endif
            string statusText = isHybridCLREnabled ? "HybridCLR 已启用" : "HybridCLR 已禁用";
            MessageType statusType = isHybridCLREnabled ? MessageType.Info : MessageType.Warning;

            EditorGUILayout.HelpBox(statusText, statusType);
        }
        EditorGUILayout.EndVertical();
        GUILayout.Space(10);
    }
}

[InitializeOnLoad]
internal static class HotUpdateAssemblyManifestBuilder
{
    static HotUpdateAssemblyManifestBuilder()
    {
        // 脚本/asmdef 变化触发域重载后，自动重算依赖顺序，避免继续打包旧顺序清单。
        ScheduleSync();
    }

    [MenuItem("HybridCLR/Build/Sync Hot Update Assembly Manifest", false, 90)]
    public static void SyncHotUpdateAssemblyManifest()
    {
        try
        {
            List<string> configuredAssemblies = HotUpdateAssemblyManifest.Normalize(Settings.UpdateSetting.HotUpdateAssemblies);
            if (configuredAssemblies.Count == 0)
            {
                Debug.LogWarning("[HotUpdateManifest] UpdateSetting.HotUpdateAssemblies 为空，跳过同步。");
                return;
            }

            UnityEditor.Compilation.Assembly[] playerAssemblies = CompilationPipeline.GetAssemblies(AssembliesType.Player);
            List<string> sortedAssemblies = SortByDependencies(configuredAssemblies, playerAssemblies, out List<string> dependencyEdges);
            var manifest = new HotUpdateAssemblyManifest { HotUpdateAssemblies = sortedAssemblies };
            string json = manifest.ToJson();

            string assetPath = Path.Combine(
                Settings.UpdateSetting.GetHotUpdateAssemblyAssetPath(),
                HotUpdateAssemblyManifest.ManifestJsonAssetName).Replace('\\', '/');
            string relativePath = assetPath.Substring("Assets/".Length).Replace('/', Path.DirectorySeparatorChar);
            string fullPath = Path.Combine(Application.dataPath, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));

            if (!File.Exists(fullPath) || !string.Equals(File.ReadAllText(fullPath), json, StringComparison.Ordinal))
            {
                File.WriteAllText(fullPath, json);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
            }

            Debug.Log(
                $"[HotUpdateManifest] 同步完成。加载顺序：{string.Join(" -> ", sortedAssemblies)}\n" +
                $"依赖边（被依赖程序集 -> 使用方）：{(dependencyEdges.Count == 0 ? "无" : string.Join("; ", dependencyEdges))}\n" +
                $"JSON：{assetPath}");
        }
        catch (Exception e)
        {
            // 依赖缺失或循环时保留旧清单，不写入可能错误的加载顺序。
            Debug.LogError($"[HotUpdateManifest] 同步失败，未覆盖现有清单：{e}");
        }
    }

    public static void ScheduleSync()
    {
        EditorApplication.delayCall -= SyncHotUpdateAssemblyManifest;
        EditorApplication.delayCall += SyncHotUpdateAssemblyManifest;
    }

    private static List<string> SortByDependencies(
        List<string> configuredAssemblies,
        IEnumerable<UnityEditor.Compilation.Assembly> playerAssemblies,
        out List<string> dependencyEdges)
    {
        var configuredNames = configuredAssemblies
            .Select(Path.GetFileNameWithoutExtension)
            .ToList();
        var configuredSet = new HashSet<string>(configuredNames, StringComparer.Ordinal);
        if (configuredSet.Count != configuredNames.Count)
        {
            throw new InvalidOperationException("HotUpdateAssemblies 中存在同名程序集配置。");
        }

        var compiledByName = new Dictionary<string, UnityEditor.Compilation.Assembly>(StringComparer.Ordinal);
        foreach (UnityEditor.Compilation.Assembly assembly in playerAssemblies)
        {
            if (assembly == null || string.IsNullOrWhiteSpace(assembly.name))
            {
                continue;
            }

            if (!compiledByName.ContainsKey(assembly.name))
            {
                compiledByName.Add(assembly.name, assembly);
            }
        }

        var dependents = configuredNames.ToDictionary(
            name => name,
            _ => new List<string>(),
            StringComparer.Ordinal);
        var indegree = new Dictionary<string, int>(StringComparer.Ordinal);
        dependencyEdges = new List<string>();

        foreach (string assemblyName in configuredNames)
        {
            if (!compiledByName.TryGetValue(assemblyName, out UnityEditor.Compilation.Assembly assembly))
            {
                throw new InvalidOperationException(
                    $"配置的热更程序集 {assemblyName}.dll 不在当前 Player 编译程序集列表中；请检查 asmdef、平台条件与 HotUpdateAssemblies。");
            }

            var assemblyDependencies = new HashSet<string>(StringComparer.Ordinal);
            foreach (UnityEditor.Compilation.Assembly reference in assembly.assemblyReferences)
            {
                if (reference != null && configuredSet.Contains(reference.name) && assemblyDependencies.Add(reference.name))
                {
                    dependents[reference.name].Add(assemblyName);
                    dependencyEdges.Add($"{reference.name}.dll -> {assemblyName}.dll");
                }
            }

            indegree.Add(assemblyName, assemblyDependencies.Count);
        }

        // 每轮按 UpdateSetting 原有顺序选择可加载节点；无依赖节点之间保持稳定顺序。
        var sortedNames = new List<string>(configuredNames.Count);
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        while (sortedNames.Count < configuredNames.Count)
        {
            string readyAssembly = configuredNames.FirstOrDefault(
                name => !emitted.Contains(name) && indegree[name] == 0);
            if (readyAssembly == null)
            {
                var unresolved = configuredNames.Where(name => !emitted.Contains(name));
                throw new InvalidOperationException(
                    "热更程序集依赖存在循环，无法生成加载顺序。涉及程序集：" +
                    string.Join(", ", unresolved.Select(name => name + ".dll")));
            }

            emitted.Add(readyAssembly);
            sortedNames.Add(readyAssembly);
            foreach (string dependent in dependents[readyAssembly])
            {
                indegree[dependent]--;
            }
        }

        var fileNamesByAssembly = configuredNames
            .Select((name, index) => new { name, fileName = configuredAssemblies[index] })
            .ToDictionary(item => item.name, item => item.fileName, StringComparer.Ordinal);
        return sortedNames.Select(name => fileNamesByAssembly[name]).ToList();
    }
}
