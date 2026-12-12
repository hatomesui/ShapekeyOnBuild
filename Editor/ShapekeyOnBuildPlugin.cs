using nadena.dev.ndmf;
using SuiSite.Tools.Editor;
using UnityEngine;

[assembly: ExportsPlugin(typeof(ShapekeyOnBuildPlugin))]

namespace SuiSite.Tools.Editor
{
    /// <summary>
    /// ビルドの最初期(Resolving)で登録シェイプキーをビルド時の値へ戻し、コンポーネントを削除する。
    /// MA のブレンドシェイプ同期や AAO の固定化より前に走るので、それらも戻した値を基準に処理する。
    /// </summary>
    [RunsOnAllPlatforms]
    internal class ShapekeyOnBuildPlugin : Plugin<ShapekeyOnBuildPlugin>
    {
        public override string QualifiedName => "suisite.tools.shapekey-on-build";
        public override string DisplayName => "Shapekey On Build";

        protected override void Configure()
        {
            InPhase(BuildPhase.Resolving)
                .BeforePlugin("nadena.dev.modular-avatar")
                .Run("Reset shape keys for build", ctx =>
                {
                    foreach (var component in ctx.AvatarRootObject.GetComponentsInChildren<ShapekeyOnBuild>(true))
                    {
                        Apply(component);
                        Object.DestroyImmediate(component);
                    }
                });
        }

        internal static void Apply(ShapekeyOnBuild component)
        {
            var renderer = component.ResolveRenderer();
            if (renderer == null || renderer.sharedMesh == null)
            {
                Debug.LogWarning($"[Shapekey On Build] Renderer または Mesh が未設定です: {component.name}", component);
                return;
            }

            var mesh = renderer.sharedMesh;
            foreach (var target in component.targets)
            {
                if (target == null || string.IsNullOrWhiteSpace(target.shapekeyName)) continue;

                var index = mesh.GetBlendShapeIndex(target.shapekeyName);
                if (index < 0)
                {
                    Debug.LogWarning($"[Shapekey On Build] シェイプキー '{target.shapekeyName}' が見つかりません: {renderer.name} / {mesh.name}", renderer);
                    continue;
                }

                renderer.SetBlendShapeWeight(index, target.valueOnBuild);
            }
        }
    }
}
