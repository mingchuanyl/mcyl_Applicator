using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;
using nadena.dev.ndmf;

// 注册 NDMF 插件
[assembly: ExportsPlugin(typeof(VRCNDMFPlugins.ShadowTogglePlugin))]

namespace VRCNDMFPlugins
{
    /// <summary>
    /// 根据 Avatar 根节点上的 ShadowToggleConfig，生成「阴影开关」参数 + FX 层。
    ///
    /// 重要：本插件只在构建期修改「构建用的副本」——
    ///   * FX Controller 先 Object.Instantiate 克隆，再挂回 descriptor 的副本；
    ///   * VRCExpressionParameters 同样克隆后再改；
    ///   * 生成的 clip 用 ctx.AssetSaver 注册，随本次构建一起打包。
    /// 因此源工程里的 .controller / 表达式参数资产在上传或退出后保持原样，不会被写脏。
    /// </summary>
    public class ShadowTogglePlugin : Plugin<ShadowTogglePlugin>
    {
        public override string QualifiedName => "com.mcyl.applicator.shadowtoggle";
        public override string DisplayName => "Auto Shadow Toggle Generator";

        private const string ShadowPropertyName = "_UseShadow";
        private const string LayerPrefix = "ShadowToggle_";
        private const int ExpressionParameterBudgetBits = 256;

        protected override void Configure()
        {
            // 改动画机属于 Transforming 阶段（动画服务所在阶段），不是 Generating。
            InPhase(BuildPhase.Transforming).Run("Generate Shadow Toggle", ctx =>
            {
                var root = ctx.AvatarRootObject;

                var config = root.GetComponent<ShadowToggleConfig>();
                if (config == null) return; // 模型没挂配置组件，跳过

                try
                {
                    var descriptor = root.GetComponent<VRCAvatarDescriptor>();
                    if (descriptor == null) return;

                    if (string.IsNullOrWhiteSpace(config.parameterName))
                    {
                        Debug.LogWarning("[ShadowToggle] 参数名为空，已跳过生成。");
                        return;
                    }

                    // ---------- 1. 克隆 FX Controller（绝不写用户的源资产） ----------
                    var fx = CloneFxController(descriptor, ctx);
                    if (fx == null)
                    {
                        Debug.LogWarning("[ShadowToggle] 未找到有效的 FX Controller，跳过生成。");
                        return;
                    }

                    // ---------- 2. 收集需要驱动的材质属性，生成开关 clip ----------
                    var clipOn = new AnimationClip { name = $"Shadow_ON_{config.parameterName}" };
                    var clipOff = new AnimationClip { name = $"Shadow_OFF_{config.parameterName}" };

                    if (!BuildShadowClips(root, clipOn, clipOff))
                    {
                        Debug.Log("[ShadowToggle] 模型中未找到包含 _UseShadow 属性的材质，不进行修改。");
                        return;
                    }

                    ctx.AssetSaver.SaveAsset(clipOn);
                    ctx.AssetSaver.SaveAsset(clipOff);

                    // ---------- 3. 写入参数 + 层 ----------
                    InjectIntoAnimator(fx, config, clipOn, clipOff);

                    // ---------- 4. 表达式参数（克隆后写，并检查 256 bit 预算） ----------
                    InjectIntoVRCParameters(descriptor, config, ctx);
                }
                finally
                {
                    // 配置组件用完即删，避免残留在 Avatar 上（虽然 INDMFEditorOnly 也会被剥离）
                    if (config != null) Object.DestroyImmediate(config);
                }
            });
        }

        /// <summary>
        /// 把 descriptor 上的 FX 层换成构建期克隆体；返回 null 表示没有可用的 FX 动画机。
        /// </summary>
        private static AnimatorController CloneFxController(VRCAvatarDescriptor descriptor, BuildContext ctx)
        {
            var layers = descriptor.baseAnimationLayers;
            int fxIndex = -1;

            for (int i = 0; i < layers.Length; i++)
            {
                if (layers[i].type == VRCAvatarDescriptor.AnimLayerType.FX)
                {
                    fxIndex = i;
                    break;
                }
            }

            if (fxIndex < 0) return null;

            var source = layers[fxIndex].animatorController as AnimatorController;
            if (source == null) return null;

            var clone = Object.Instantiate(source);
            clone.name = source.name + " (ShadowToggle Build)";

            var layer = layers[fxIndex];
            layer.animatorController = clone;
            layer.isDefault = false;
            layers[fxIndex] = layer;
            descriptor.baseAnimationLayers = layers;

            ctx.AssetSaver.SaveAsset(clone);
            return clone;
        }

        /// <summary>
        /// 为每个带 _UseShadow 的材质生成开/关曲线。返回 false 表示没有任何可驱动的材质。
        /// </summary>
        private static bool BuildShadowClips(GameObject root, AnimationClip clipOn, AnimationClip clipOff)
        {
            bool hasAnyShadowMaterial = false;
            var renderers = root.GetComponentsInChildren<Renderer>(true);

            foreach (var renderer in renderers)
            {
                var path = AnimationUtility.CalculateTransformPath(renderer.transform, root.transform);
                var materials = renderer.sharedMaterials;

                for (int i = 0; i < materials.Length; i++)
                {
                    var mat = materials[i];
                    if (mat == null || !mat.HasProperty(ShadowPropertyName)) continue;

                    hasAnyShadowMaterial = true;

                    // 多材质插槽的属性绑定后缀为 [索引]
                    string propName = i == 0
                        ? $"material.{ShadowPropertyName}"
                        : $"material[{i}].{ShadowPropertyName}";

                    var binding = EditorCurveBinding.FloatCurve(path, renderer.GetType(), propName);

                    // 两帧常量曲线，确保状态间切换稳定
                    var curveOn = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(1f / 60f, 1f));
                    var curveOff = new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(1f / 60f, 0f));

                    AnimationUtility.SetEditorCurve(clipOn, binding, curveOn);
                    AnimationUtility.SetEditorCurve(clipOff, binding, curveOff);
                }
            }

            return hasAnyShadowMaterial;
        }

        private static void InjectIntoAnimator(AnimatorController fx, ShadowToggleConfig config,
            AnimationClip on, AnimationClip off)
        {
            string paramName = config.parameterName;
            string layerName = LayerPrefix + paramName;

            if (!fx.parameters.Any(p => p.name == paramName))
            {
                fx.AddParameter(paramName, AnimatorControllerParameterType.Int);
            }

            // 克隆体上如果已有同名层（旧版插件遗留在源资产里的），先清掉，避免层越堆越多
            var cleaned = fx.layers.Where(l => l.name != layerName).ToArray();
            if (cleaned.Length != fx.layers.Length) fx.layers = cleaned;

            fx.AddLayer(layerName);

            var layers = fx.layers;
            var layer = layers[layers.Length - 1];
            layer.defaultWeight = 1f;
            layers[layers.Length - 1] = layer;
            fx.layers = layers;

            var sm = layer.stateMachine;

            var stateOn = sm.AddState("Shadow ON", new Vector3(300, 100, 0));
            stateOn.motion = on;

            var stateOff = sm.AddState("Shadow OFF", new Vector3(300, 200, 0));
            stateOff.motion = off;

            sm.defaultState = config.defaultValue == 1 ? stateOn : stateOff;

            // ON <-> OFF 两态互转；不再用 AnyState + NotEqual，避免每帧重复触发
            var toOff = stateOn.AddTransition(stateOff);
            toOff.AddCondition(AnimatorConditionMode.Equals, 0, paramName);
            toOff.hasExitTime = false;
            toOff.exitTime = 0f;
            toOff.duration = 0f;

            var toOn = stateOff.AddTransition(stateOn);
            toOn.AddCondition(AnimatorConditionMode.Equals, 1, paramName);
            toOn.hasExitTime = false;
            toOn.exitTime = 0f;
            toOn.duration = 0f;
        }

        private static void InjectIntoVRCParameters(VRCAvatarDescriptor descriptor, ShadowToggleConfig config,
            BuildContext ctx)
        {
            var source = descriptor.expressionParameters;

            VRCExpressionParameters target;
            if (source == null)
            {
                // 没有表达式参数资产时新建一个，否则参数只在本地生效、不同步
                target = ScriptableObject.CreateInstance<VRCExpressionParameters>();
                target.name = "ExpressionParameters (ShadowToggle Build)";
                target.parameters = new VRCExpressionParameters.Parameter[0];
            }
            else
            {
                target = Object.Instantiate(source);
                target.name = source.name + " (ShadowToggle Build)";
            }

            var parameters = target.parameters ?? new VRCExpressionParameters.Parameter[0];

            if (!parameters.Any(x => x != null && x.name == config.parameterName))
            {
                int usedBits = parameters
                    .Where(x => x != null)
                    .Sum(x => x.valueType == VRCExpressionParameters.ValueType.Bool ? 1 : 8);

                // Int 参数占 8 bit
                if (usedBits + 8 > ExpressionParameterBudgetBits)
                {
                    Debug.LogWarning(
                        $"[ShadowToggle] 表达式参数已用 {usedBits}/256 bit，再加 Int 参数 '{config.parameterName}' 会超出上限，" +
                        "VRChat 上传时会报参数超限。请先精简其它参数。");
                }

                parameters = parameters
                    .Concat(new[]
                    {
                        new VRCExpressionParameters.Parameter
                        {
                            name = config.parameterName,
                            valueType = VRCExpressionParameters.ValueType.Int,
                            defaultValue = config.defaultValue,
                            saved = true
                        }
                    })
                    .ToArray();

                target.parameters = parameters;
            }

            // 挂到构建副本的 descriptor 上；源资产不受影响
            descriptor.expressionParameters = target;
            ctx.AssetSaver.SaveAsset(target);
        }
    }
}
