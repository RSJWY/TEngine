using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Sirenix.OdinInspector.Editor;

namespace TEngine.Editor.Audio
{
    /// <summary>
    /// 音效预设 Inspector：显示地址/参数校验结果，并提供隔离试听。
    /// </summary>
    /// <remarks>
    /// 试听走 <see cref="AudioPreviewService"/>，不初始化游戏模块、不建立持久缓存保留、不修改预设字段。
    /// 选 Clip 辅助地址必须由使用者确认与资源收集规则一致，工具不会静默回写猜测出来的地址。
    /// </remarks>
    [CustomEditor(typeof(AudioPreset))]
    internal sealed class AudioPresetInspector : OdinEditor
    {
        private readonly List<string> _problems = new List<string>();
        private bool _loopPreview;
        private AudioClip _resolvedClip;
        private double _nextIdCheck;
        private readonly List<string> _duplicateIds = new List<string>();

        public override void OnInspectorGUI()
        {
            base.OnInspectorGUI();

            AudioPreset preset = (AudioPreset)target;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("地址校验", EditorStyles.boldLabel);

            _problems.Clear();
            preset.Validate(_problems);
            if (EditorApplication.timeSinceStartup >= _nextIdCheck || GUI.changed)
            {
                _nextIdCheck = EditorApplication.timeSinceStartup + 1d;
                _duplicateIds.Clear();
                if (!string.IsNullOrEmpty(preset.PresetId))
                {
                    foreach (string guid in AssetDatabase.FindAssets("t:AudioPreset"))
                    {
                        string path = AssetDatabase.GUIDToAssetPath(guid);
                        AudioPreset other = AssetDatabase.LoadAssetAtPath<AudioPreset>(path);
                        if (other != null && other != preset && other.PresetId == preset.PresetId)
                        {
                            _duplicateIds.Add("PresetId 重复：" + path);
                        }
                    }
                }
            }
            _problems.AddRange(_duplicateIds);

            if (_problems.Count == 0)
            {
                EditorGUILayout.HelpBox("预设参数校验通过。", MessageType.Info);
            }
            else
            {
                for (int i = 0; i < _problems.Count; i++)
                {
                    EditorGUILayout.HelpBox(_problems[i], MessageType.Warning);
                }
            }

            DrawAddressResolution(preset);
            DrawPreview(preset);
        }

        private void DrawAddressResolution(AudioPreset preset)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Clip 辅助解析", EditorStyles.boldLabel);

            AudioClip clip = preset.EditorClip;
            if (clip == null)
            {
                EditorGUILayout.HelpBox("未指定 EditorClip：只能手工填写运行时资源地址。", MessageType.None);
                return;
            }

            string assetPath = AssetDatabase.GetAssetPath(clip);
            EditorGUILayout.LabelField("资源路径", string.IsNullOrEmpty(assetPath) ? "(不在资源数据库中)" : assetPath);

            if (string.IsNullOrEmpty(assetPath))
            {
                EditorGUILayout.HelpBox("这是一个运行时对象或外部资源，不能当成编辑器资源预览。", MessageType.Warning);
                return;
            }

            if (clip.name != preset.Location && assetPath != preset.Location)
            {
                EditorGUILayout.HelpBox(
                    "当前地址与 Clip 资源路径不一致。本工具不会自动写回地址，请确认与资源收集规则一致后手动填写。",
                    MessageType.Warning);
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("复制资源路径"))
            {
                EditorGUIUtility.systemCopyBuffer = assetPath;
            }

            EditorGUILayout.EndHorizontal();
        }

        private void DrawPreview(AudioPreset preset)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("隔离试听", EditorStyles.boldLabel);

            if (!Application.isPlaying && preset.EditorClip == null)
            {
                EditorGUILayout.HelpBox("没有可试听的 Clip，请先在预设上指定 EditorClip。", MessageType.None);
                return;
            }

            EditorGUILayout.HelpBox(
                Application.isPlaying ? "通过独立运行时作用域试听，停止只影响工具自己的请求。"
                : "使用 Unity 编辑器共享预览通道，仅试听本地 Clip（不验证运行时音量/Mixer/空间效果）。试听期间请勿启动其他 Clip 预览。",
                MessageType.Info);

            _loopPreview = EditorGUILayout.ToggleLeft("循环试听（仅预览）", _loopPreview);

            EditorGUILayout.BeginHorizontal();
            bool playing = AudioPreviewService.IsPlaying && AudioPreviewService.CurrentClip == preset.EditorClip;

            if (!playing)
            {
                if (GUILayout.Button("试听"))
                {
                    AudioPreviewService.Play(this, preset, _loopPreview);
                }
            }
            else if (GUILayout.Button("停止"))
            {
                AudioPreviewService.Stop();
            }

            EditorGUILayout.EndHorizontal();
            if (!string.IsNullOrEmpty(AudioPreviewService.Error))
            {
                EditorGUILayout.HelpBox(AudioPreviewService.Error, MessageType.Warning);
            }

            EditorGUI.BeginDisabledGroup(true);
            EditorGUILayout.LabelField("状态", playing ? "试听中" : "空闲");
            EditorGUI.EndDisabledGroup();

            // 试听中持续刷新状态
            if (playing)
            {
                Repaint();
            }
        }

        protected override void OnDisable()
        {
            // Inspector 切换目标或关闭窗口时停止工具自有声音
            AudioPreviewService.StopOwned(this);
            base.OnDisable();
        }
    }
}
