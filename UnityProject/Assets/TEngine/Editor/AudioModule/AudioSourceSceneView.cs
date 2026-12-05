using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TEngine.Editor.Audio
{
    /// <summary>
    /// 运行中声源的只读可视化：位置、最小/最大距离参考球、跟随目标连线与参数标签。
    /// </summary>
    /// <remarks>
    /// <para>默认关闭，避免大量声音时场景拥挤；通过菜单「Tools/音频/切换声源可视化」开启。</para>
    /// <para>只读取 <see cref="IAudioModule.CreateSnapshot"/>，不修改声源 Transform、不自动添加或移动 AudioListener。</para>
    /// <para>距离球是参考范围，不等同任意 Custom 衰减曲线的实际静音边界。</para>
    /// </remarks>
    [InitializeOnLoad]
    internal static class AudioSourceSceneView
    {
        private const float RefreshInterval = 0.25f;

        private static bool _enabled;
        private static double _nextRefresh;
        private static AudioModuleSnapshot _snapshot;
        private static readonly List<AudioRequestSnapshot> _visible = new List<AudioRequestSnapshot>();
        private static readonly Dictionary<long, string> _labels = new Dictionary<long, string>();
        private static bool _showAll;

        static AudioSourceSceneView()
        {
            _enabled = EditorPrefs.GetBool(EnabledPrefKey, false);
            SceneView.duringSceneGui += OnSceneGui;
            EditorApplication.playModeStateChanged += _ => { _snapshot = null; _labels.Clear(); _nextRefresh = 0; };
        }

        private static string EnabledPrefKey => "TEngine.Audio.SceneVisualization";

        [MenuItem("Tools/音频/切换声源可视化")]
        private static void Toggle()
        {
            _enabled = !_enabled;
            _snapshot = null;
            _labels.Clear();
            EditorPrefs.SetBool(EnabledPrefKey, _enabled);
            SceneView.RepaintAll();
        }

        [MenuItem("Tools/音频/切换声源可视化", true)]
        private static bool ToggleValidate()
        {
            Menu.SetChecked("Tools/音频/切换声源可视化", _enabled);
            return true;
        }

        [MenuItem("Tools/音频/显示全部声源")]
        private static void ToggleAll()
        {
            _showAll = !_showAll;
            SceneView.RepaintAll();
        }

        [MenuItem("Tools/音频/显示全部声源", true)]
        private static bool ToggleAllValidate()
        {
            Menu.SetChecked("Tools/音频/显示全部声源", _showAll);
            return true;
        }

        private static void OnSceneGui(SceneView sceneView)
        {
            if (!_enabled || !Application.isPlaying)
            {
                return;
            }

            RefreshSnapshot();

            List<AudioRequestSnapshot> requests = _snapshot?.Requests;
            if (requests == null || requests.Count == 0)
            {
                return;
            }

            _visible.Clear();
            GameObject selected = Selection.activeGameObject;
            for (int i = 0; i < requests.Count; i++)
            {
                AudioRequestSnapshot request = requests[i];
                if (request.SourceInstanceId != 0 && (_showAll || (selected != null && selected.GetInstanceID() == request.SourceInstanceId))
                    && (request.SpatialMode == AudioSpatialMode.WorldPosition || request.SpatialMode == AudioSpatialMode.FollowTarget))
                {
                    _visible.Add(request);
                }
            }

            if (_visible.Count == 0)
            {
                return;
            }

            var originalDepth = Handles.zTest;
            Color originalColor = Handles.color;
            try
            {
                Handles.zTest = UnityEngine.Rendering.CompareFunction.LessEqual;
                for (int i = 0; i < _visible.Count; i++)
                {
                    DrawRequest(_visible[i], sceneView);
                }
            }
            finally
            {
                Handles.zTest = originalDepth;
                Handles.color = originalColor;
            }
        }

        private static void DrawRequest(AudioRequestSnapshot request, SceneView sceneView)
        {
            Vector3 position = request.WorldPosition;

            Handles.color = new Color(0.25f, 0.85f, 1f, 0.85f);
            Handles.DrawWireDisc(position, Vector3.up, 0.1f);
            Handles.SphereHandleCap(0, position, Quaternion.identity, 0.15f, EventType.Repaint);
            if (request.FollowTargetValid)
            {
                Handles.DrawLine(position, request.FollowTargetPosition);
            }

            Handles.color = new Color(0.25f, 0.85f, 1f, 0.28f);
            if (request.MinDistance > 0f)
            {
                Handles.DrawWireDisc(position, Vector3.up, request.MinDistance);
                Handles.DrawWireDisc(position, Vector3.right, request.MinDistance);
                Handles.DrawWireDisc(position, Vector3.forward, request.MinDistance);
            }

            if (request.MaxDistance > request.MinDistance)
            {
                Handles.DrawWireDisc(position, Vector3.up, request.MaxDistance);
                Handles.DrawWireDisc(position, Vector3.right, request.MaxDistance);
                Handles.DrawWireDisc(position, Vector3.forward, request.MaxDistance);
            }

            if (Event.current != null && Event.current.type == EventType.Repaint)
            {
                if (_labels.TryGetValue(request.Id, out string label))
                    Handles.Label(position + Vector3.up * 0.35f, label);
            }
        }

        private static void RefreshSnapshot()
        {
            double now = EditorApplication.timeSinceStartup;
            if (_snapshot != null && now < _nextRefresh)
            {
                return;
            }

            _nextRefresh = now + RefreshInterval;
            try
            {
                // 编辑器工具只通过框架的模块门面读取快照，不引用热更业务程序集
                IAudioModule audio = ModuleSystem.GetModule<IAudioModule>();
                _snapshot = audio != null ? audio.CreateSnapshot() : null;
                _labels.Clear();
                if (_snapshot?.Requests != null)
                {
                    foreach (AudioRequestSnapshot request in _snapshot.Requests)
                    {
                        _labels[request.Id] = request.Location + "\n" + request.SpatialMode + " / " + request.State
                            + $"\n混合 {request.SpatialBlend:0.##} 距离 {request.MinDistance:0.##}-{request.MaxDistance:0.##} Doppler {request.DopplerLevel:0.##}"
                            + "\n预设: " + request.PresetId + " 作用域: " + request.ScopeName;
                    }
                }
            }
            catch (System.Exception)
            {
                // 模块尚未就绪或处于关闭过程：本帧不绘制
                _snapshot = null;
            }
        }
    }
}
