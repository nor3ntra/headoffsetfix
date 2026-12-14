using System;
using System.Collections;
using System.Collections.Generic;
using BoneLib;
using BoneLib.BoneMenu;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppSLZ.Marrow;
using Il2CppSLZ.VRMK;
using Avatar = Il2CppSLZ.VRMK.Avatar;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UObj = UnityEngine.Object;

[assembly: MelonInfo(typeof(HeadOffsetFixer.Core), "HeadOffsetFixer", "1.3.1", "nor3ntra", null)]
[assembly: MelonGame("Stress Level Zero", "BONELAB")]
[assembly: MelonPriority(300)]

namespace HeadOffsetFixer
{
    public struct SafeBonePairing
    {
        public Transform sourceBone;
        public Transform destinationBone;

        public void Copy()
        {
            if (sourceBone == null || destinationBone == null)
                return;

            destinationBone.SetPositionAndRotation(sourceBone.position, sourceBone.rotation);

            // Clone bones are detached from the animated hierarchy. Preserve their world scale.
            Transform parent = destinationBone.parent;
            Vector3 parentScale = parent != null ? parent.lossyScale : Vector3.one;
            Vector3 worldScale = sourceBone.lossyScale;
            destinationBone.localScale = new Vector3(
                DivideScale(worldScale.x, parentScale.x, sourceBone.localScale.x),
                DivideScale(worldScale.y, parentScale.y, sourceBone.localScale.y),
                DivideScale(worldScale.z, parentScale.z, sourceBone.localScale.z));
        }

        private static float DivideScale(float worldScale, float parentScale, float fallback)
        {
            return Mathf.Abs(parentScale) > 0.00001f ? worldScale / parentScale : fallback;
        }
    }

    public struct SafeRendererPairing
    {
        public Renderer sourceRenderer;
        public Renderer destinationRenderer;

        public void Copy()
        {
            if (sourceRenderer == null || destinationRenderer == null)
                return;

            // Share the same assets; do not instantiate a new material on every update.
            destinationRenderer.sharedMaterials = sourceRenderer.sharedMaterials;

            if (sourceRenderer is SkinnedMeshRenderer sourceSkinned &&
                destinationRenderer is SkinnedMeshRenderer destinationSkinned &&
                destinationSkinned.sharedMesh != sourceSkinned.sharedMesh)
            {
                destinationSkinned.sharedMesh = sourceSkinned.sharedMesh;
            }

            if (sourceRenderer is MeshRenderer sourceMeshRenderer &&
                destinationRenderer is MeshRenderer destinationMeshRenderer)
            {
                MeshFilter sourceFilter = sourceMeshRenderer.GetComponent<MeshFilter>();
                MeshFilter destinationFilter = destinationMeshRenderer.GetComponent<MeshFilter>();
                if (sourceFilter != null && destinationFilter != null &&
                    destinationFilter.sharedMesh != sourceFilter.sharedMesh)
                {
                    destinationFilter.sharedMesh = sourceFilter.sharedMesh;
                }
            }

            if (Core.UsesIconBillboard(destinationRenderer))
            {
                destinationRenderer.forceRenderingOff = true;
                return;
            }

            destinationRenderer.forceRenderingOff = false;
            destinationRenderer.enabled = sourceRenderer.enabled &&
                                          sourceRenderer.gameObject.activeInHierarchy;
        }
    }

    public sealed class Core : MelonMod
    {
        public static Avatar headlessAvatarClone;
        public static Animator headlessAvatarCloneAnimator;
        public static GameObject headlessAvatarCloneRoot;

        public static readonly List<SafeBonePairing> safeBonePairings = new List<SafeBonePairing>();
        public static readonly List<SafeRendererPairing> safeRendererPairings = new List<SafeRendererPairing>();
        public static readonly List<Renderer> selfRenderers = new List<Renderer>();
        public static readonly List<Renderer> cloneAvatarRenderers = new List<Renderer>();

        public static bool ignoreSpectator = true;
        public static Camera lastBeginRenderCam;

        private static bool _buildingClone;

        public override void OnInitializeMelon()
        {
            RenderPipelineManager.beginCameraRendering +=
                Il2CppSystem.Action<ScriptableRenderContext, Camera>.op_Implicit(
                    (Action<ScriptableRenderContext, Camera>)OnBeginCameraRendering);

            Page page = Page.Root.CreatePage("HeadOffsetFixer", Color.green, 0, true);
            page.CreateBool("Ignore Spectator Camera", Color.yellow, ignoreSpectator,
                Il2CppSystem.Action<bool>.op_Implicit((Action<bool>)(value => ignoreSpectator = value)));

            LoggerInstance.Msg("HeadOffsetFixer 1.3.1 initialized (path-based rig pairing).");
            MelonCoroutines.Start(InitialAvatarBuild());
        }

        private static IEnumerator InitialAvatarBuild()
        {
            // The player rig is not guaranteed to exist when the mod initializes.
            for (int attempt = 0; attempt < 300; attempt++)
            {
                yield return null;
                RigManager manager = Player.RigManager;
                if (manager != null && manager.avatar != null)
                {
                    MelonCoroutines.Start(RebuildForCurrentAvatar(manager));
                    yield break;
                }
            }
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            lastBeginRenderCam = camera;
            CheckRenderLoop(camera);
        }

        public static void CheckRenderLoop(Camera camera)
        {
            if (!Player.HandsExist || !Player.Avatar || camera == null)
                return;

            bool useOriginal = camera.name == "Headset" ||
                               (camera.name == "Spectator Camera" && ignoreSpectator);

            if (useOriginal || !IsCloneReady())
            {
                ToggleAvatarVisibility(selfRenderers, true);
                ToggleAvatarVisibility(cloneAvatarRenderers, false);
            }
            else
            {
                ToggleAvatarVisibility(selfRenderers, false);
                ToggleAvatarVisibility(cloneAvatarRenderers, true);
            }
        }

        private static bool IsCloneReady()
        {
            // Never hide the original unless every source renderer has a clone match.
            return headlessAvatarClone != null &&
                   headlessAvatarCloneRoot != null &&
                   cloneAvatarRenderers.Count > 0 &&
                   selfRenderers.Count > 0 &&
                   safeRendererPairings.Count == selfRenderers.Count;
        }

        public static void EnforceVisibility(bool showClone)
        {
            if (!Player.HandsExist || !Player.Avatar)
                return;

            if (showClone && IsCloneReady())
            {
                ToggleAvatarVisibility(selfRenderers, false);
                ToggleAvatarVisibility(cloneAvatarRenderers, true);
            }
            else
            {
                ToggleAvatarVisibility(selfRenderers, true);
                ToggleAvatarVisibility(cloneAvatarRenderers, false);
            }
        }

        private static void ToggleAvatarVisibility(List<Renderer> renderers, bool show)
        {
            for (int i = 0; i < renderers.Count; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer != null)
                    renderer.forceRenderingOff = !show || UsesIconBillboard(renderer);
            }
        }

        private static void ResetCloneState()
        {
            headlessAvatarClone = null;
            headlessAvatarCloneAnimator = null;
            headlessAvatarCloneRoot = null;
            safeBonePairings.Clear();
            safeRendererPairings.Clear();
            selfRenderers.Clear();
            cloneAvatarRenderers.Clear();
        }

        public static IEnumerator RebuildForCurrentAvatar(RigManager manager)
        {
            return WaitForRigToUpdateAvatar(manager);
        }

        private static IEnumerator WaitForRigToUpdateAvatar(RigManager manager)
        {
            if (_buildingClone)
                yield break;

            _buildingClone = true;
            for (int i = 0; i < 3; i++)
                yield return null;

            try
            {
                BuildClone(manager);
            }
            catch (Exception exception)
            {
                MelonLogger.Error($"Failed to build avatar clone: {exception}");
                if (headlessAvatarCloneRoot != null)
                    UObj.DestroyImmediate(headlessAvatarCloneRoot);
                ResetCloneState();
            }
            finally
            {
                _buildingClone = false;
            }
        }

        private static void BuildClone(RigManager manager)
        {
            if (manager == null || manager.avatar == null || manager.avatar.animator == null)
                return;

            selfRenderers.Clear();
            foreach (Renderer renderer in manager.avatar.gameObject.GetComponentsInChildren<Renderer>(true))
                if (renderer != null)
                    selfRenderers.Add(renderer);

            GameObject disabledContainer = new GameObject("DISABLED CONTAINER");
            disabledContainer.SetActive(false);

            GameObject cloneObject = UObj.Instantiate<GameObject>(
                manager.avatar.gameObject, disabledContainer.transform);
            CleanClone(cloneObject);
            cloneObject.transform.SetParent(null, true);
            UObj.Destroy(disabledContainer);

            Avatar cloneAvatar = cloneObject.GetComponentInChildren<Avatar>(true);
            if (cloneAvatar == null || cloneAvatar.animator == null)
            {
                MelonLogger.Warning("Avatar clone has no valid Avatar/Animator; keeping the original visible.");
                UObj.DestroyImmediate(cloneObject);
                return;
            }

            headlessAvatarClone = cloneAvatar;
            headlessAvatarCloneAnimator = cloneAvatar.animator;
            headlessAvatarCloneRoot = cloneObject;

            foreach (SkinnedMeshRenderer hairMesh in headlessAvatarClone.hairMeshes)
                if (hairMesh != null)
                    hairMesh.shadowCastingMode = ShadowCastingMode.On;

            cloneAvatarRenderers.Clear();
            foreach (Renderer renderer in cloneObject.GetComponentsInChildren<Renderer>(true))
                if (renderer != null)
                    cloneAvatarRenderers.Add(renderer);

            // Capture paths before any clone transforms are reparented.
            SaveAllValidRenderers(manager.avatar.gameObject, cloneObject);
            SaveAllValidBones(
                manager.avatar.animator, headlessAvatarCloneAnimator,
                manager.avatar.gameObject, cloneObject);
            DetachCloneRendererObjects(cloneObject.transform);

            cloneObject.name = "HEADFIX DISPLAY CLONE";
            MelonLogger.Msg(
                $"Avatar clone ready: {safeBonePairings.Count} matched bones, " +
                $"{safeRendererPairings.Count}/{selfRenderers.Count} matched renderers.");

            if (!IsCloneReady())
                MelonLogger.Warning("Clone renderer matching was incomplete; the original avatar will remain visible.");
        }

        private static void CleanClone(GameObject cloneAvatar)
        {
            foreach (MonoBehaviour component in cloneAvatar.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (component == null)
                    continue;
                if (((Il2CppObjectBase)component).TryCast<Avatar>() != null)
                    continue;
                UObj.DestroyImmediate(component);
            }

            foreach (ConfigurableJoint component in cloneAvatar.GetComponentsInChildren<ConfigurableJoint>(true))
                if (component != null)
                    UObj.DestroyImmediate(component);
            foreach (Collider component in cloneAvatar.GetComponentsInChildren<Collider>(true))
                if (component != null)
                    UObj.DestroyImmediate(component);
            foreach (Rigidbody component in cloneAvatar.GetComponentsInChildren<Rigidbody>(true))
                if (component != null)
                    UObj.DestroyImmediate(component);
            foreach (InteractableHost component in cloneAvatar.GetComponentsInChildren<InteractableHost>(true))
                if (component != null)
                    UObj.DestroyImmediate(component);
        }

        private static void SaveAllValidBones(
            Animator source,
            Animator destination,
            GameObject sourceAvatarRoot,
            GameObject destinationAvatarRoot)
        {
            safeBonePairings.Clear();
            if (source == null || destination == null ||
                sourceAvatarRoot == null || destinationAvatarRoot == null)
                return;

            List<Transform> sourceBones = GetAllBones(sourceAvatarRoot);
            Dictionary<string, Transform> destinationByPath =
                BuildTransformPathMap(destinationAvatarRoot.transform);

            for (int i = 0; i < sourceBones.Count; i++)
            {
                Transform sourceBone = sourceBones[i];
                if (sourceBone == null ||
                    !TryGetRelativePath(sourceBone, sourceAvatarRoot.transform, out string path))
                    continue;

                if (!destinationByPath.TryGetValue(path, out Transform destinationBone) ||
                    destinationBone == null)
                    continue;

                safeBonePairings.Add(new SafeBonePairing
                {
                    sourceBone = sourceBone,
                    destinationBone = destinationBone
                });
            }

            // Detach clone bones from their animator hierarchy so its Animator cannot
            // overwrite the copied pose between camera renders.
            for (int i = 0; i < safeBonePairings.Count; i++)
            {
                Transform destinationBone = safeBonePairings[i].destinationBone;
                if (destinationBone != null &&
                    destinationBone != destination.transform &&
                    destinationBone.IsChildOf(destination.transform))
                {
                    destinationBone.SetParent(destination.transform, true);
                }
            }
        }

        private static List<Transform> GetAllBones(GameObject root)
        {
            List<Transform> bones = new List<Transform>();
            HashSet<int> seenInstanceIds = new HashSet<int>();

            foreach (SkinnedMeshRenderer renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (renderer == null)
                    continue;
                AddBone(renderer.rootBone, bones, seenInstanceIds);
                var rendererBones = renderer.bones;
                if (rendererBones == null)
                    continue;
                foreach (Transform bone in rendererBones)
                    AddBone(bone, bones, seenInstanceIds);
            }

            return bones;
        }

        private static void AddBone(Transform bone, List<Transform> bones, HashSet<int> seenInstanceIds)
        {
            if (bone == null)
                return;
            if (seenInstanceIds.Add(bone.GetInstanceID()))
                bones.Add(bone);
        }

        private static Dictionary<string, Transform> BuildTransformPathMap(Transform root)
        {
            Dictionary<string, Transform> map =
                new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
            {
                if (transform != null &&
                    TryGetRelativePath(transform, root, out string path))
                {
                    map[path] = transform;
                }
            }
            return map;
        }

        // Sibling indices disambiguate repeated object names in the same hierarchy.
        private static bool TryGetRelativePath(Transform target, Transform root, out string path)
        {
            path = string.Empty;
            if (target == null || root == null)
                return false;
            if (target == root)
                return true;

            List<string> segments = new List<string>(16);
            Transform current = target;
            while (current != null && current != root && segments.Count < 256)
            {
                segments.Add(current.GetSiblingIndex().ToString() + ":" + current.name);
                current = current.parent;
            }

            if (current != root)
                return false;
            segments.Reverse();
            path = string.Join("/", segments);
            return true;
        }

        private static void SaveAllValidRenderers(GameObject source, GameObject destination)
        {
            safeRendererPairings.Clear();
            if (source == null || destination == null)
                return;

            Dictionary<string, Queue<Renderer>> destinationByKey =
                new Dictionary<string, Queue<Renderer>>(StringComparer.Ordinal);

            foreach (Renderer destinationRenderer in destination.GetComponentsInChildren<Renderer>(true))
            {
                if (destinationRenderer == null ||
                    !TryGetRelativePath(destinationRenderer.transform, destination.transform, out string path))
                    continue;

                string key = MakeRendererKey(path, destinationRenderer);
                if (!destinationByKey.TryGetValue(key, out Queue<Renderer> matches))
                {
                    matches = new Queue<Renderer>();
                    destinationByKey.Add(key, matches);
                }
                matches.Enqueue(destinationRenderer);
            }

            foreach (Renderer sourceRenderer in source.GetComponentsInChildren<Renderer>(true))
            {
                if (sourceRenderer == null ||
                    !TryGetRelativePath(sourceRenderer.transform, source.transform, out string path))
                    continue;

                string key = MakeRendererKey(path, sourceRenderer);
                if (!destinationByKey.TryGetValue(key, out Queue<Renderer> matches) ||
                    matches.Count == 0)
                    continue;

                safeRendererPairings.Add(new SafeRendererPairing
                {
                    sourceRenderer = sourceRenderer,
                    destinationRenderer = matches.Dequeue()
                });
            }
        }

        private static void DetachCloneRendererObjects(Transform cloneRoot)
        {
            for (int i = 0; i < safeRendererPairings.Count; i++)
            {
                Renderer renderer = safeRendererPairings[i].destinationRenderer;
                if (renderer == null)
                    continue;
                if (renderer.transform != cloneRoot)
                    renderer.transform.SetParent(cloneRoot, true);
                renderer.gameObject.SetActive(true);
            }
        }

        private static string MakeRendererKey(string path, Renderer renderer)
        {
            return path + "|" + renderer.GetType().FullName;
        }

        public static bool UsesIconBillboard(Renderer renderer)
        {
            if (renderer == null)
                return false;
            var materials = renderer.sharedMaterials;
            if (materials == null)
                return false;
            for (int i = 0; i < materials.Length; i++)
            {
                Material material = materials[i];
                if (material != null && material.shader != null &&
                    material.shader.name == "SLZ/Icon Billboard")
                    return true;
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(UniversalRenderPipeline), "RenderSingleCamera", new Type[]
    {
        typeof(ScriptableRenderContext), typeof(Camera)
    })]
    public static class RenderSingleCameraPatch
    {
        public static void Prefix(ScriptableRenderContext context, Camera camera)
        {
            Core.EnforceVisibility(true);
        }
    }

    [HarmonyPatch(typeof(UniversalRenderPipeline), "RenderSingleCamera", new Type[]
    {
        typeof(ScriptableRenderContext), typeof(Camera)
    })]
    public static class RenderSingleCameraPatchPostfix
    {
        public static void Postfix(ScriptableRenderContext context, Camera camera)
        {
            Core.CheckRenderLoop(Core.lastBeginRenderCam);
        }
    }

    [HarmonyPatch(typeof(PlayerAvatarArt), "UpdateAvatarHead")]
    public static class PlayerArtPatch
    {
        public static void Prefix(PlayerAvatarArt __instance)
        {
            try
            {
                if (__instance == null || __instance._openCtrlRig == null ||
                    Core.headlessAvatarCloneAnimator == null || Player.RigManager == null)
                    return;

                Rig openRig = (Rig)__instance._openCtrlRig;
                if (openRig.manager == null ||
                    ((UObj)openRig.manager).GetInstanceID() !=
                    ((UObj)Player.RigManager).GetInstanceID())
                    return;

                for (int i = 0; i < Core.safeBonePairings.Count; i++)
                    Core.safeBonePairings[i].Copy();
                for (int i = 0; i < Core.safeRendererPairings.Count; i++)
                    Core.safeRendererPairings[i].Copy();
            }
            catch (Exception exception)
            {
                MelonLogger.Warning($"Avatar synchronisation skipped: {exception.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(ArtRig), "SetArtOutputAvatar")]
    public static class RigmanagerAvatarSwitchEventPatch
    {
        public static void Postfix(ArtRig __instance, PhysicsRig inRig, Avatar avatar)
        {
            try
            {
                if (Player.RigManager == null || inRig == null)
                    return;

                Rig rig = (Rig)inRig;
                if (rig.manager == null ||
                    ((UObj)rig.manager).GetInstanceID() != ((UObj)Player.RigManager).GetInstanceID())
                    return;

                if (Core.headlessAvatarCloneRoot != null)
                    UObj.DestroyImmediate(Core.headlessAvatarCloneRoot);

                Core.headlessAvatarClone = null;
                Core.headlessAvatarCloneAnimator = null;
                Core.headlessAvatarCloneRoot = null;
                Core.safeBonePairings.Clear();
                Core.safeRendererPairings.Clear();
                Core.selfRenderers.Clear();
                Core.cloneAvatarRenderers.Clear();

                MelonCoroutines.Start(Core.RebuildForCurrentAvatar(rig.manager));
            }
            catch (Exception exception)
            {
                MelonLogger.Error($"Avatar switch handling failed: {exception}");
            }
        }
    }
}