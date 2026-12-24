using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 工具启动器：集中管理本机常用外部工具（exe/bat/cmd），一键启动。
/// 可选在启动时把当前 Unity 项目根目录作为参数传入。
/// 工具列表通过 EditorPrefs 保存在本机，重开 Unity 后仍然保留。
/// </summary>
public sealed class ToolLauncherWindow : EditorWindow
{
    [System.Serializable]
    public class ToolEntry
    {
        public string name;
        public string path;
        public bool openProjectFolder;

        public ToolEntry()
        {
        }

        public ToolEntry(string name, string path, bool openProjectFolder)
        {
            this.name = name;
            this.path = path;
            this.openProjectFolder = openProjectFolder;
        }
    }

    [System.Serializable]
    public class ToolEntryList
    {
        public List<ToolEntry> entries = new List<ToolEntry>();
    }

    private const string PrefsKey = "ToolLauncherWindow_Entries";

    private List<ToolEntry> entries = new List<ToolEntry>();

    // 添加新工具用的临时输入
    private string newName = "";
    private string newPath = "";
    private bool newOpenProjectFolder = true;
    private Vector2 scrollPos;

    [MenuItem("Tools/AI工具/工具启动器")]
    public static void ShowWindow()
    {
        var window = GetWindow<ToolLauncherWindow>("工具启动器");
        window.minSize = new Vector2(460, 320);
    }

    private void OnEnable()
    {
        LoadEntries();
    }

    private void OnDisable()
    {
        SaveEntries();
    }

    private void LoadEntries()
    {
        entries.Clear();
        string json = EditorPrefs.GetString(PrefsKey, "");
        if (string.IsNullOrEmpty(json))
            return;

        var wrapper = JsonUtility.FromJson<ToolEntryList>(json);
        if (wrapper != null && wrapper.entries != null)
            entries = wrapper.entries;
    }

    private void SaveEntries()
    {
        var wrapper = new ToolEntryList { entries = entries };
        EditorPrefs.SetString(PrefsKey, JsonUtility.ToJson(wrapper, true));
    }

    private void OnGUI()
    {
        GUILayout.Label("工具启动器", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("添加常用工具的可执行文件路径，点击「执行」启动。配置保存在本机，重开 Unity 仍然保留。", MessageType.None);

        DrawAddSection();
        EditorGUILayout.Space(8);
        DrawListSection();
    }

    private void DrawAddSection()
    {
        EditorGUILayout.LabelField("添加新工具", EditorStyles.boldLabel);

        newName = EditorGUILayout.TextField("名称", newName);

        EditorGUILayout.BeginHorizontal();
        newPath = EditorGUILayout.TextField("路径", newPath);
        if (GUILayout.Button("浏览", GUILayout.Width(48)))
        {
            string selected = EditorUtility.OpenFilePanel("选择可执行文件", "", "exe,bat,cmd");
            if (!string.IsNullOrEmpty(selected))
                newPath = selected;
        }
        EditorGUILayout.EndHorizontal();

        newOpenProjectFolder = EditorGUILayout.Toggle(
            new GUIContent("自动传入项目路径", "启动时把当前 Unity 项目根目录作为第一个参数传给工具"), newOpenProjectFolder);

        if (GUILayout.Button("添加", GUILayout.Height(24)))
        {
            if (string.IsNullOrWhiteSpace(newName) || string.IsNullOrWhiteSpace(newPath))
            {
                EditorUtility.DisplayDialog("提示", "请先填写名称和路径。", "确定");
                return;
            }
            entries.Add(new ToolEntry(newName.Trim(), newPath.Trim(), newOpenProjectFolder));
            newName = "";
            newPath = "";
            newOpenProjectFolder = true;
            SaveEntries();
        }
    }

    private void DrawListSection()
    {
        EditorGUILayout.LabelField("已添加的工具", EditorStyles.boldLabel);

        if (entries.Count == 0)
        {
            EditorGUILayout.HelpBox("暂无工具，先在上方添加。", MessageType.None);
            return;
        }

        scrollPos = EditorGUILayout.BeginScrollView(scrollPos);

        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            EditorGUILayout.BeginVertical("box");

            // 名称 + 路径（路径不存在时整行标红提示）
            EditorGUILayout.BeginHorizontal();
            bool exists = !string.IsNullOrEmpty(entry.path) && File.Exists(entry.path);
            Color oldColor = GUI.color;
            if (!exists)
                GUI.color = new Color(1f, 0.5f, 0.5f);

            GUILayout.Label(string.IsNullOrEmpty(entry.name) ? "(未命名)" : entry.name, EditorStyles.boldLabel, GUILayout.Width(110));
            GUILayout.Label(entry.path, EditorStyles.miniLabel);

            GUI.color = oldColor;
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("执行"))
                LaunchTool(entry);
            if (GUILayout.Button("删除", GUILayout.Width(80)))
            {
                if (EditorUtility.DisplayDialog("确认删除", $"确定要删除「{entry.name}」吗？", "删除", "取消"))
                {
                    entries.RemoveAt(i);
                    SaveEntries();
                    GUIUtility.ExitGUI();
                }
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
        }

        EditorGUILayout.EndScrollView();

        if (GUILayout.Button("清空全部"))
        {
            if (EditorUtility.DisplayDialog("确认清空", "确定要清空所有工具吗？此操作不可撤销。", "清空", "取消"))
            {
                entries.Clear();
                SaveEntries();
            }
        }
    }

    private void LaunchTool(ToolEntry entry)
    {
        if (string.IsNullOrEmpty(entry.path) || !File.Exists(entry.path))
        {
            EditorUtility.DisplayDialog("启动失败", $"找不到文件：\n{entry.path}", "确定");
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = entry.path,
                UseShellExecute = true
            };
            if (entry.openProjectFolder)
                startInfo.Arguments = $"\"{Path.GetDirectoryName(Application.dataPath)}\"";
            Process.Start(startInfo);
        }
        catch (System.Exception e)
        {
            EditorUtility.DisplayDialog("启动失败", e.Message, "确定");
        }
    }
}
