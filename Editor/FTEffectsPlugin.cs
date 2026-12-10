using AnimatorAsCode.V1;
using FTEffects.Editor;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEngine;
using VRC.SDK3.Avatars.Components;

[assembly: ExportsPlugin(typeof(FTEffectsPlugin))]

namespace FTEffects.Editor
{
    public sealed class FTEffectsPlugin : Plugin<FTEffectsPlugin>
    {
        public override string QualifiedName => "gosha.ft-effects";
        public override string DisplayName => "FT Effects";

        protected override void Configure()
        {
            InPhase(BuildPhase.Generating)
                .BeforePlugin("nadena.dev.modular-avatar")
                .Run("Generate FT Effects FX layer", Generate);
        }

        private static void Generate(BuildContext ctx)
        {
            var comps = ctx.AvatarRootTransform.GetComponentsInChildren<FTEffectsComponent>(true);
            foreach (var comp in comps)
            {
                var result = FTEffectsBuilder.Build(comp, ctx.AvatarRootTransform, new NdmfContainer(ctx));
                foreach (var w in result.Warnings) Debug.LogWarning($"[FT Effects] {comp.name}: {w}", comp);

                var merge = comp.gameObject.AddComponent<ModularAvatarMergeAnimator>();
                merge.animator = result.Controller;
                merge.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
                merge.pathMode = MergeAnimatorPathMode.Absolute;
                merge.matchAvatarWriteDefaults = false;
                merge.deleteAttachedAnimator = true;

                Object.DestroyImmediate(comp);
            }
        }

        private sealed class NdmfContainer : IAacAssetContainerProvider
        {
            private readonly BuildContext _ctx;
            public NdmfContainer(BuildContext ctx) => _ctx = ctx;
            public void SaveAsPersistenceRequired(Object objectToAdd) => _ctx.AssetSaver.SaveAsset(objectToAdd);
            public void SaveAsRegular(Object objectToAdd) => _ctx.AssetSaver.SaveAsset(objectToAdd);
            public void ClearPreviousAssets() { }
        }
    }
}
