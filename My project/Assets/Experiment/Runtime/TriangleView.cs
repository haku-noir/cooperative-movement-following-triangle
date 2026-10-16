using System.Collections.Generic;
using FollowingTriangle.Core;
using UnityEngine;

namespace FollowingTriangle.Runtime
{
    /// <summary>
    /// 身体三角形を 1 つ描画する。自己三角形にも相手三角形にも、同じクラスの同じ設定で使う。
    ///
    /// 統制上の要点：
    ///   * このクラスは <see cref="Condition"/> を知らない。受け取るのは
    ///     <see cref="TriangleVisualConfig"/> だけであり、条件ごとの分岐は
    ///     <see cref="ConditionVisuals"/> 側に一箇所だけ存在する。
    ///     したがって C1 と C2 は、このクラスから見て完全に同一の入力になる。
    ///   * 「自己か相手か」を表すフィールドも持たない。自他で見た目を変える経路が存在しない
    ///     （仕様書 §4.2, §4.3）。
    ///
    /// 仕様書 §10-2（自己と相手が重なった際の描画順序・深度テストの扱い）は未確定のため、
    /// 現状は不透明・通常の深度テストという Unity 既定のままにしてある。
    /// </summary>
    [DisallowMultipleComponent]
    public class TriangleView : MonoBehaviour
    {
        [SerializeField]
        [Tooltip("頂点球と辺に使うシェーダ。既定は URP/Unlit。" +
                 "Unlit にしているのは、照明由来の陰影が奥行き手がかりとして混入するのを避けるため。")]
        private Shader shader;

        private Transform[] vertexSpheres;
        private LineRenderer edgeRenderer;
        private Material vertexMaterial;
        private Material edgeMaterial;

        // 中点の球と、中点三角形を描く線分。
        // 点線は LineRenderer 1 本では表現できない（連続した折れ線しか描けない）ので、
        // 線分ごとに LineRenderer を用意して使い回す。必要な本数は破線の分割数で変わる。
        private Transform[] midpointSpheres;
        private Transform medialRoot;
        private readonly List<LineRenderer> medialSegments = new List<LineRenderer>();
        private readonly List<Vector3> dashStarts = new List<Vector3>();
        private readonly List<Vector3> dashEnds = new List<Vector3>();
        private TriangleVisualConfig config;
        private bool built;
        private bool configured;
        private bool notConfiguredReported;

        /// <summary>現在の表示状態。ApplyConfig が非表示中に辺を有効化しないために持つ。</summary>
        private bool visible;

        private const string DefaultShaderName = "Universal Render Pipeline/Unlit";
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        /// <summary>描画パラメータを適用する。条件が変わるたびに呼ぶ。</summary>
        public void Configure(TriangleVisualConfig visualConfig)
        {
            config = visualConfig;
            EnsureBuilt();
            configured = true;
            ApplyConfig();
        }

        /// <summary>3 頂点のワールド座標を与える。毎フレーム呼ぶ。</summary>
        public void SetVertices(Vector3 v0, Vector3 v1, Vector3 v2)
        {
            EnsureBuilt();
            WarnIfNotConfigured();

            vertexSpheres[0].position = v0;
            vertexSpheres[1].position = v1;
            vertexSpheres[2].position = v2;

            if (config.drawEdges)
            {
                edgeRenderer.SetPosition(0, v0);
                edgeRenderer.SetPosition(1, v1);
                edgeRenderer.SetPosition(2, v2);
            }

            UpdateMedial(v0, v1, v2);
        }

        /// <summary>
        /// 中点の球と中点三角形を更新する。
        ///
        /// 中点三角形は元の三角形に対して必ず上下反転・半分の大きさになる（幾何の性質）。
        /// 2 つ重ねるとトライフォースの形になる。
        /// </summary>
        private void UpdateMedial(Vector3 v0, Vector3 v1, Vector3 v2)
        {
            if (!config.drawMidpoints && !config.drawMedialTriangle) return;

            MedialTriangle.Midpoints(v0, v1, v2, out var m01, out var m12, out var m20);

            if (config.drawMidpoints)
            {
                midpointSpheres[0].position = m01;
                midpointSpheres[1].position = m12;
                midpointSpheres[2].position = m20;
            }

            if (!config.drawMedialTriangle) return;

            MedialTriangle.BuildSegments(
                v0, v1, v2, config.medialLineStyle,
                config.medialDashLength, config.medialGapLength,
                dashStarts, dashEnds);

            EnsureMedialSegments(dashStarts.Count);

            for (int i = 0; i < medialSegments.Count; i++)
            {
                var segment = medialSegments[i];
                bool used = i < dashStarts.Count;

                // 使わない分は無効にするだけで消さない。破線の本数は辺の長さで
                // 毎フレーム変わりうるので、作り直すとゴミが出続ける。
                segment.enabled = used && visible;
                if (!used) continue;

                segment.SetPosition(0, dashStarts[i]);
                segment.SetPosition(1, dashEnds[i]);
            }
        }

        private void EnsureMedialSegments(int count)
        {
            while (medialSegments.Count < count)
            {
                var segmentObject = new GameObject($"Medial {medialSegments.Count}");
                segmentObject.transform.SetParent(medialRoot, worldPositionStays: false);

                var line = segmentObject.AddComponent<LineRenderer>();
                line.useWorldSpace = true;
                line.positionCount = 2;
                line.numCapVertices = 0;
                line.numCornerVertices = 0;
                line.sharedMaterial = edgeMaterial;
                line.widthMultiplier = config.medialLineWidth;
                DisableShadows(line);

                medialSegments.Add(line);
            }
        }

        /// <summary>三角形全体の表示・非表示。</summary>
        public void SetVisible(bool visible)
        {
            EnsureBuilt();
            if (visible) WarnIfNotConfigured();

            SetActiveInternal(visible);
        }

        private void Awake() => EnsureBuilt();

        private void EnsureBuilt()
        {
            if (built) return;
            built = true;

            var resolvedShader = shader != null ? shader : Shader.Find(DefaultShaderName);
            if (resolvedShader == null)
            {
                // URP が見つからない構成でも描画自体は続けられるようにする。
                resolvedShader = Shader.Find("Unlit/Color");
            }

            vertexMaterial = new Material(resolvedShader) { name = "TriangleVertex (runtime)" };
            edgeMaterial = new Material(resolvedShader) { name = "TriangleEdge (runtime)" };

            vertexSpheres = new Transform[3];
            for (int i = 0; i < 3; i++)
            {
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.name = $"V{i}";
                sphere.transform.SetParent(transform, worldPositionStays: false);

                // コライダは不要。物理演算が刺激に干渉する余地を残さない。
                var collider = sphere.GetComponent<Collider>();
                if (collider != null) DestroySafely(collider);

                var renderer = sphere.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = vertexMaterial;
                DisableShadows(renderer);

                vertexSpheres[i] = sphere.transform;
            }

            // 中点の球。頂点と同じ作り方で、大きさだけ別に持つ。
            midpointSpheres = new Transform[3];
            for (int i = 0; i < 3; i++)
            {
                var sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                sphere.name = $"M{i}";
                sphere.transform.SetParent(transform, worldPositionStays: false);

                var midCollider = sphere.GetComponent<Collider>();
                if (midCollider != null) DestroySafely(midCollider);

                var midRenderer = sphere.GetComponent<MeshRenderer>();
                midRenderer.sharedMaterial = vertexMaterial;
                DisableShadows(midRenderer);

                midpointSpheres[i] = sphere.transform;
            }

            var medialObject = new GameObject("Medial Triangle");
            medialObject.transform.SetParent(transform, worldPositionStays: false);
            medialRoot = medialObject.transform;

            var edgeObject = new GameObject("Edges");
            edgeObject.transform.SetParent(transform, worldPositionStays: false);
            edgeRenderer = edgeObject.AddComponent<LineRenderer>();
            edgeRenderer.useWorldSpace = true;
            edgeRenderer.positionCount = 3;
            edgeRenderer.loop = true;
            edgeRenderer.numCapVertices = 0;
            edgeRenderer.numCornerVertices = 0;
            edgeRenderer.sharedMaterial = edgeMaterial;
            DisableShadows(edgeRenderer);

            // 生成直後は Unity の既定値が入っている。球プリミティブは scale 1 で
            // 直径 1 m、LineRenderer は enabled = true で線幅 1 m。
            // Configure を待たずに描くと、頂点球が仕様 (0.03 m) の 33 倍で出て、
            // さらに条件に関係なく辺が出る。辺は C3 のみの要因 (§4.1) なので、
            // C1 の教示より前に見せると「三角形」という枠組みを与えてしまい、
            // §0.2 が測ろうとしている操作そのものが汚染される。
            //
            // そこで既定値のまま描かせない。config は未設定なら全ゼロなので、
            // ApplyConfig で直径 0・辺なしになり、さらに非表示で伏せておく。
            ApplyConfig();
            SetActiveInternal(false);
        }

        /// <summary>
        /// Configure を待たずに描こうとしたことを知らせる。
        ///
        /// 黙って何も出ないと「なぜ三角形が見えないのか」で詰まるので、
        /// 理由を 1 回だけログに出す。逆に黙って既定値で描くと、
        /// 1 m の球と条件無視の辺が出たまま実験が進む（実際にそうなった）。
        /// </summary>
        private void WarnIfNotConfigured()
        {
            if (configured || notConfiguredReported) return;
            notConfiguredReported = true;

            Debug.LogError(
                $"[{nameof(TriangleView)}] Configure を呼ぶ前に描画しようとしました。" +
                "頂点球の直径も辺の有無も未設定のため、何も表示されません。" +
                "ConditionVisuals から設定を渡してください (§4.1, §4.2)。", this);
        }

        private void SetActiveInternal(bool shouldBeVisible)
        {
            visible = shouldBeVisible;

            foreach (var sphere in vertexSpheres)
            {
                sphere.gameObject.SetActive(shouldBeVisible);
            }

            foreach (var sphere in midpointSpheres)
            {
                sphere.gameObject.SetActive(shouldBeVisible && config.drawMidpoints);
            }

            edgeRenderer.enabled = shouldBeVisible && config.drawEdges;

            foreach (var segment in medialSegments)
            {
                segment.enabled = shouldBeVisible && config.drawMedialTriangle;
            }
        }

        private void ApplyConfig()
        {
            float diameter = config.vertexSphereDiameter;
            foreach (var sphere in vertexSpheres)
            {
                // Unity の球プリミティブは scale 1 で直径 1 m。
                sphere.localScale = new Vector3(diameter, diameter, diameter);
            }

            SetColor(vertexMaterial, config.vertexColor);
            SetColor(edgeMaterial, config.edgeColor);

            float midDiameter = config.midpointSphereDiameter;
            foreach (var sphere in midpointSpheres)
            {
                sphere.localScale = new Vector3(midDiameter, midDiameter, midDiameter);
                sphere.gameObject.SetActive(visible && config.drawMidpoints);
            }

            edgeRenderer.widthMultiplier = config.edgeLineWidth;

            // 非表示のときに辺だけ復活させない。Configure は表示状態を変えない。
            edgeRenderer.enabled = visible && config.drawEdges;

            foreach (var segment in medialSegments)
            {
                segment.widthMultiplier = config.medialLineWidth;
                segment.enabled = visible && config.drawMedialTriangle;
            }
        }

        private static void SetColor(Material material, Color color)
        {
            // URP は _BaseColor、ビルトインの Unlit/Color は _Color を使う。
            if (material.HasProperty(BaseColorId)) material.SetColor(BaseColorId, color);
            if (material.HasProperty(ColorId)) material.SetColor(ColorId, color);
        }

        private static void DisableShadows(Renderer renderer)
        {
            // 仕様書 §4.4：影による追加手がかりを避ける。
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        private void OnDestroy()
        {
            if (vertexMaterial != null) DestroySafely(vertexMaterial);
            if (edgeMaterial != null) DestroySafely(edgeMaterial);
        }

        /// <summary>
        /// Destroy はエディタモードで使えない。
        /// 実行中は Destroy、それ以外は DestroyImmediate を使う。
        /// BackgroundRoom.Rebuild と同じ扱いに揃えてある。
        ///
        /// これを分けておくと、このコンポーネントを EditMode テストから
        /// 直接組み立てて実寸を検証できる。頂点球の直径は仕様書 §4.1 の
        /// 中心的な値なので、実機の目視だけに頼りたくない。
        /// </summary>
        private static void DestroySafely(Object target)
        {
            if (Application.isPlaying) Destroy(target);
            else DestroyImmediate(target);
        }
    }
}
