using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace LastTruck.Networking.EditorTools
{
    /// <summary>
    /// 메뉴 "LastTruck > Character > 새 캐릭터 모델 적용 (New Folder 10종)".
    /// (해당 캐릭터의 머티리얼이 아직 없으면 Unity가 스크립트를 불러온 뒤 한 번 자동으로 실행된다)
    ///
    /// Mixamo 뼈대(Blender/Tripo) 캐릭터 FBX를 기존 캐릭터 프리팹에 넣는 도구. 캐릭터마다:
    ///  1. 머티리얼 [이름]_Stylized.mat 생성 (캐릭터 공용 셰이더, KayKit 캐릭터와 같은 설정 + 각자 basecolor 텍스처)
    ///  2. FBX 임포트: Humanoid 아바타, 머티리얼 연결, 기존 캐릭터와 키가 같도록 Scale Factor 조정
    ///  3. 싱글용 프리팹과 NetworkPlayer_ 프리팹의 모델(메쉬+뼈대)을 FBX로 교체, Avatar 교체, 오른손 무기 자리(handslot.r)
    /// 스크립트/능력/스탯은 그대로 둔다.
    /// </summary>
    [InitializeOnLoad]
    public static class CharacterTripoModelTool
    {
        private const string TemplateMaterialPath = "Assets/KayKit/Characters/KayKit - Adventurers (for Unity)/Materials/engineer.mat"; // 캐릭터 공용 셰이더(LastTruck/StylizedCharacter) 설정
        private const string AutoRunKey = "LastTruck.CharacterTripoModelTool.AutoRan.v29";

        private struct Entry
        {
            public string Fbx, Texture, Material, Prefab, Network;
            public bool Auto;   // Unity가 스크립트를 불러올 때 아직 적용 안 됐으면 자동 적용
        }

        private const string AppliedListPath = "Assets/LastTruck/Character/Baked/applied_models.txt";

        private static string AppliedKey(Entry e) => e.Prefab + "|" + AssetDatabase.AssetPathToGUID(e.Fbx);

        private static bool IsApplied(Entry e)
        {
            if (!System.IO.File.Exists(AppliedListPath)) return false;
            return System.IO.File.ReadAllLines(AppliedListPath).Contains(AppliedKey(e));
        }

        private static void MarkApplied(Entry e)
        {
            if (IsApplied(e)) return;
            if (!AssetDatabase.IsValidFolder(BakedDir)) AssetDatabase.CreateFolder("Assets/LastTruck/Character", "Baked");
            System.IO.File.AppendAllText(AppliedListPath, AppliedKey(e) + "\n");
            AssetDatabase.ImportAsset(AppliedListPath);
        }

        private const string NewModelDir = "Assets/LastTruck/New Folder";

        /// <summary>새 캐릭터 모델 10개 (New Folder의 FBX → 기존 캐릭터 프리팹 + NetworkPlayer_ 프리팹).</summary>
        private static readonly Entry[] Entries =
        {
            Make("blackSmith", "blackSmith_man_3d_model_basecolor", "BlackSmith"),
            Make("boxer", "boxer_character_3d_model_basecolor", "Boxer"),
            Make("chef", "chef_character_3d_model_basecolor", "Chef"),
            Make("explorer", "explorer_boy_3d_model_basecolor", "Explorer"),
            Make("miner", "miner_character_3d_model_basecolor", "Miner"),
            Make("nurse", "nurse_character_3d_model_basecolor", "Nurse"),
            Make("police", "police_officer_3d_model_basecolor", "Police"),
            Make("repair", "repair_worker_3d_model_basecolor", "Mechanic"),
            Make("scientist_2", "scientist_boy_3d_model_basecolor", "Scientist"),   // 2번째 과학자 모델 (예전: scientist)
            Make("soidier", "soldier_character_3d_model_basecolor", "Army"),
        };

        private static Entry Make(string fbx, string texture, string prefab) => new Entry
        {
            Fbx = $"{NewModelDir}/{fbx}.fbx",
            Texture = $"{NewModelDir}/{texture}.jpg",
            Material = $"Assets/LastTruck/Materials/{prefab}_Character.mat",
            Prefab = $"Assets/LastTruck/Character/Prefabs/{prefab}.prefab",
            Network = $"Assets/LastTruck/Multiplayer/Prefabs/Characters/NetworkPlayer_{prefab}.prefab",
            Auto = false,
        };

        static CharacterTripoModelTool()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChangedForFeet;
            EditorApplication.playModeStateChanged += OnPlayModeChangedForFeet;
            EditorApplication.playModeStateChanged -= OnPlayModeChangedForPortraits;
            EditorApplication.playModeStateChanged += OnPlayModeChangedForPortraits;
            if (!System.IO.File.Exists(PosedPortraitMarker)) EditorPrefs.SetBool(PosedPortraitPrefKey, true);
            EditorApplication.playModeStateChanged -= OnPlayModeChangedForHeadshots;
            EditorApplication.playModeStateChanged += OnPlayModeChangedForHeadshots;
            if (!System.IO.File.Exists(HeadshotMarker)) EditorPrefs.SetBool(HeadshotPrefKey, true);
            if (SessionState.GetBool(AutoRunKey, false)) return;
            SessionState.SetBool(AutoRunKey, true);
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                // 한 번만: 새 캐릭터 10개 전체 적용 (모델/셰이더/크기/네트워크 프리팹/캐릭터 선택/초상화)
                if (!System.IO.File.Exists(TenSetupMarker))
                {
                    string tenLog = SetupAllCharacters();
                    Debug.Log("[CharacterTripoModelTool] 캐릭터 10개 적용\n" + tenLog);
                    EditorUtility.DisplayDialog("캐릭터 10개 적용", tenLog.Length > 3000 ? tenLog.Substring(0, 3000) + "\n...(콘솔에 전체 내용)" : tenLog, "확인");
                    return;
                }
                RestoreAllPrefabs();
                if (!System.IO.File.Exists(Scientist2Marker))
                {
                    string scLog = ApplyScientist2();
                    Debug.Log("[CharacterTripoModelTool] 과학자 모델 교체 (scientist_2)\n" + scLog);
                }
                if (!System.IO.File.Exists(SingleAvatarFixMarker))
                {
                    string sLog = FixFloatingSingleAvatars();
                    Debug.Log("[CharacterTripoModelTool] 싱글 캐릭터 아바타 다시 만들기\n" + sLog);
                    EditorPrefs.SetBool(MeasureFeetPrefKey, true); // 다음 플레이 한 번만 발 높이 확인
                }
                if (!System.IO.File.Exists(AvatarFixMarker))
                {
                    string aLog = FixFloatingNetworkAvatars();
                    Debug.Log("[CharacterTripoModelTool] 떠 있는 캐릭터 아바타 다시 만들기\n" + aLog);
                }
                if (!System.IO.File.Exists(FeetRevertMarker))
                {
                    string rLog = RevertFeetV2();
                    Debug.Log("[CharacterTripoModelTool] 발 높이 되돌리기\n" + rLog);
                }
                if (!System.IO.File.Exists(PortraitMarker))
                {
                    string pLog = RecaptureAllPortraits();
                    Debug.Log("[CharacterTripoModelTool] 초상화 다시 찍기\n" + pLog);
                }
            };
        }

        private static bool NeedsApply(Entry e)
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(e.Fbx) == null) return false;
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(e.Prefab);
            if (prefab == null) return false;
            Animator animator = prefab.GetComponentInChildren<Animator>(true);
            Avatar fbxAvatar = AssetDatabase.LoadAllAssetsAtPath(e.Fbx).OfType<Avatar>().FirstOrDefault();
            return animator == null || fbxAvatar == null || animator.avatar != fbxAvatar;
        }

        [MenuItem("LastTruck/Character/새 캐릭터 모델 적용 (New Folder 10종)", priority = 202)]
        private static void Menu()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorUtility.DisplayDialog("새 캐릭터 모델 적용", "플레이 모드에서는 실행할 수 없습니다.", "확인");
                return;
            }
            if (!EditorUtility.DisplayDialog("새 캐릭터 모델 적용",
                    "캐릭터 10종 프리팹(싱글+네트워크)의 모델을 New Folder의 FBX로 다시 교체합니다.", "교체", "취소")) return;
            string log = Run(Entries);
            Debug.Log("[CharacterTripoModelTool]\n" + log);
            EditorUtility.DisplayDialog("새 캐릭터 모델 적용", log, "확인");
        }

        private static string Run(Entry[] entries)
        {
            var log = new System.Text.StringBuilder();
            foreach (Entry e in entries)
            {
                try { log.AppendLine(Apply(e)); MarkApplied(e); }
                catch (System.Exception ex) { log.AppendLine($"- {System.IO.Path.GetFileName(e.Fbx)}: 실패 ({ex.Message})"); Debug.LogException(ex); }
            }
            AssetDatabase.SaveAssets();
            // 교체 직후 저장된 뼈 위치가 FBX 원래 값(아주 작은 값)으로 남는 경우가 있어,
            // 프리팹을 다시 열어 바인드포즈 기준으로 뼈 위치를 한 번 더 맞춘다 (머리만 보이는 문제 방지).
            RestoreAllPrefabs();
            log.AppendLine();
            log.Append(FixFootHeights());
            return log.ToString();
        }

        private static string Apply(Entry e)
        {
            var log = new System.Text.StringBuilder();
            string name = System.IO.Path.GetFileNameWithoutExtension(e.Fbx);
            log.AppendLine($"[{name}]");

            GameObject source = AssetDatabase.LoadAssetAtPath<GameObject>(e.Prefab);
            if (source == null) return log + $"- 프리팹을 찾지 못했습니다: {e.Prefab}";
            if (AssetDatabase.LoadAssetAtPath<GameObject>(e.Fbx) == null) return log + $"- FBX를 찾지 못했습니다: {e.Fbx}";

            // 1) 머티리얼 (캐릭터 공용 셰이더)
            Material material = AssetDatabase.LoadAssetAtPath<Material>(e.Material);
            if (material == null)
            {
                Material template = AssetDatabase.LoadAssetAtPath<Material>(TemplateMaterialPath);
                if (template == null) return log + "- 기준 머티리얼(KayKit engineer.mat)을 찾지 못했습니다.";
                material = new Material(template) { name = System.IO.Path.GetFileNameWithoutExtension(e.Material) };
                Texture2D tex = AssetDatabase.LoadAssetAtPath<Texture2D>(e.Texture);
                if (tex != null)
                {
                    if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", tex);
                    if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", tex);
                }
                else log.AppendLine($"- 주의: 텍스처를 찾지 못했습니다 ({e.Texture})");
                AssetDatabase.CreateAsset(material, e.Material);
                log.AppendLine($"- 머티리얼 생성: {e.Material}");
            }

            // 2) FBX 임포트 설정
            var importer = (ModelImporter)AssetImporter.GetAtPath(e.Fbx);
            bool reimport = false;
            if (importer.animationType != ModelImporterAnimationType.Human) { importer.animationType = ModelImporterAnimationType.Human; reimport = true; }
            if (importer.avatarSetup != ModelImporterAvatarSetup.CreateFromThisModel) { importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel; reimport = true; }
            foreach (string matName in FbxMaterialNames(e.Fbx))
            {
                var id = new AssetImporter.SourceAssetIdentifier(typeof(Material), matName);
                if (!importer.GetExternalObjectMap().TryGetValue(id, out Object current) || current != material)
                {
                    importer.AddRemap(id, material);
                    reimport = true;
                }
            }
            if (reimport) importer.SaveAndReimport();

            // 키 맞추기: 대장장이(BlackSmith) 캐릭터의 전체 키(발끝~머리끝)와 같게 (비율은 그대로, 크기만)
            // (프리팹마다 맨 위 크기가 다를 수 있어서, 실제 보이는 키가 같도록 그 비율도 반영한다)
            GameObject reference = AssetDatabase.LoadAssetAtPath<GameObject>(HeightReferencePrefab);
            float refHeight = (s_RefWorldHeight ?? MeasureBodyHeight(reference) * ModelRootScale(reference)) / Mathf.Max(1e-4f, ModelRootScale(source));
            if (refHeight <= 0.01f) refHeight = MeasureBodyHeight(source);
            for (int i = 0; i < 2 && refHeight > 0.01f; i++)
            {
                float newHeight = MeasureBodyHeight(AssetDatabase.LoadAssetAtPath<GameObject>(e.Fbx));
                if (newHeight <= 0.0001f) break;
                float k = refHeight / newHeight;
                if (Mathf.Abs(k - 1f) < 0.01f) break;
                importer = (ModelImporter)AssetImporter.GetAtPath(e.Fbx);
                importer.globalScale *= k;
                importer.SaveAndReimport();
                log.AppendLine($"- 크기 조정 (BlackSmith 키 {refHeight:0.00}에 맞춤): Scale Factor {importer.globalScale:0.####}");
            }

            GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(e.Fbx);
            Avatar avatar = AssetDatabase.LoadAllAssetsAtPath(e.Fbx).OfType<Avatar>().FirstOrDefault();
            if (avatar == null || !avatar.isHuman || !avatar.isValid)
                log.AppendLine("- 주의: Humanoid 아바타가 올바르지 않습니다 (Rig 탭 > Configure에서 확인).");

            // 3) 모델 교체
            log.AppendLine(Swap(e.Prefab, fbx, avatar, material));
            if (AssetDatabase.LoadAssetAtPath<GameObject>(e.Network) != null)
                log.AppendLine(Swap(e.Network, fbx, avatar, material));
            else
                log.AppendLine($"- 네트워크 프리팹이 없어 건너뜀: {e.Network}");
            return log.ToString();
        }

        private static IEnumerable<string> FbxMaterialNames(string fbxPath)
        {
            var names = new HashSet<string>();
            foreach (Object o in AssetDatabase.LoadAllAssetRepresentationsAtPath(fbxPath))
                if (o is Material m) names.Add(m.name);
            GameObject fbx = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (fbx != null)
                foreach (Renderer r in fbx.GetComponentsInChildren<Renderer>(true))
                    foreach (Material m in r.sharedMaterials)
                        if (m != null && AssetDatabase.GetAssetPath(m) == fbxPath) names.Add(m.name);
            return names;
        }

        /// <summary>모델 맨 위(애니메이터가 있는 곳) 기준 머리 뼈 높이 (에셋을 꺼내지 않고 그대로 잰다).</summary>
        private static float MeasureHeadHeight(GameObject asset)
        {
            if (asset == null) return 0f;
            Animator animator = asset.GetComponentInChildren<Animator>(true);
            Transform root = animator != null ? animator.transform : asset.transform;
            Avatar avatar = animator != null ? animator.avatar : null;
            if (avatar == null) avatar = AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(asset)).OfType<Avatar>().FirstOrDefault();
            Transform head = FindHumanBone(root, avatar, "Head") ?? FindDeep(root, "head") ?? FindDeep(root, "mixamorig:Head");
            if (head == null) return 0f;
            // 루트의 위치/회전/크기는 빼고 잰다 (교체할 때 FBX를 모델 위치에 크기 1로 넣기 때문)
            return root.InverseTransformPoint(head.position).y;
        }

        /// <summary>키 기준이 되는 캐릭터 (모든 캐릭터를 이 키에 맞춘다).</summary>
        private const string HeightReferencePrefab = "Assets/LastTruck/Character/Prefabs/BlackSmith.prefab";

        /// <summary>
        /// 캐릭터 몸 전체 높이(발끝~머리끝): 스킨 메쉬들의 기본 자세 범위를 모델 맨 위(애니메이터) 기준으로 잰다.
        /// 손에 든 무기 같은 일반 메쉬는 빼고 잰다.
        /// </summary>
        private static float MeasureBodyHeight(GameObject asset)
        {
            if (asset == null) return 0f;
            Animator animator = asset.GetComponentInChildren<Animator>(true);
            Transform root = animator != null ? animator.transform : asset.transform;
            float min = float.MaxValue, max = float.MinValue;
            foreach (SkinnedMeshRenderer skin in asset.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (skin.sharedMesh == null) continue;
                Mesh mesh = skin.sharedMesh;
                // 바인드포즈 기준 정점 위치 = (뼈 기준) → 메쉬 노드 공간. 메쉬 bounds는 메쉬 노드 공간이다.
                Bounds b = mesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    Vector3 c = b.center + Vector3.Scale(b.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    float y = root.InverseTransformPoint(skin.transform.TransformPoint(c)).y;
                    min = Mathf.Min(min, y);
                    max = Mathf.Max(max, y);
                }
            }
            return max > min ? max - min : 0f;
        }

        private static float ModelRootScale(GameObject asset)
        {
            if (asset == null) return 1f;
            Animator animator = asset.GetComponentInChildren<Animator>(true);
            return (animator != null ? animator.transform : asset.transform).lossyScale.y;
        }

        private static Transform FindHumanBone(Transform root, Avatar avatar, string humanName)
        {
            if (avatar == null || !avatar.isHuman) return null;
            foreach (HumanBone hb in avatar.humanDescription.human)
                if (hb.humanName == humanName) return FindDeep(root, hb.boneName);
            return null;
        }

        private static Transform FindDeep(Transform root, string name)
        {
            foreach (Transform t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }

        /// <summary>프리팹 하나의 모델(스킨 메쉬 + 뼈대)을 FBX로 바꾼다.</summary>
        private static string Swap(string path, GameObject fbx, Avatar avatar, Material material)
        {
            string label = System.IO.Path.GetFileNameWithoutExtension(path);
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                SkinnedMeshRenderer[] oldSkins = contents.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (oldSkins.Length == 0) return $"- {label}: 스킨 메쉬가 없어 건너뜀";

                Animator animator = oldSkins[0].GetComponentInParent<Animator>(true);
                Transform modelRoot = animator != null ? animator.transform : oldSkins[0].transform.parent;
                if (modelRoot == null) return $"- {label}: 모델 위치를 찾지 못했습니다.";

                // 예전 오른손 무기 자리 (위치/방향을 새 손에 옮겨 준다)
                Avatar oldAvatar = animator != null ? animator.avatar : null;
                Transform oldHand = FindHumanBone(modelRoot, oldAvatar, "RightHand");
                Transform oldSlot = oldHand != null ? oldHand.Find("handslot.r") : FindDeep(modelRoot, "handslot.r");
                Quaternion slotRotInRoot = Quaternion.identity;
                Vector3 slotOffsetInRoot = Vector3.zero;
                bool hasOldSlot = oldSlot != null && oldHand != null;
                if (hasOldSlot)
                {
                    slotRotInRoot = Quaternion.Inverse(modelRoot.rotation) * oldSlot.rotation;
                    slotOffsetInRoot = modelRoot.InverseTransformVector(oldSlot.position - oldHand.position);
                }

                // 지울 것: 스킨 메쉬 오브젝트 + 뼈대의 최상위
                var remove = new HashSet<Transform>();
                foreach (SkinnedMeshRenderer skin in oldSkins)
                {
                    if (!skin.transform.IsChildOf(modelRoot)) continue;
                    Transform top = TopChildUnder(modelRoot, skin.transform);
                    if (top != null) remove.Add(top);
                    foreach (Transform bone in skin.bones.Where(b => b != null))
                    {
                        Transform boneTop = TopChildUnder(modelRoot, bone);
                        if (boneTop != null) remove.Add(boneTop);
                    }
                    if (skin.rootBone != null)
                    {
                        Transform rootTop = TopChildUnder(modelRoot, skin.rootBone);
                        if (rootTop != null) remove.Add(rootTop);
                    }
                }
                foreach (Transform t in remove) Object.DestroyImmediate(t.gameObject);

                // 새 모델: FBX의 자식들을 모델 위치로 옮긴다
                GameObject temp = (GameObject)Object.Instantiate(fbx);
                temp.transform.SetParent(modelRoot, false);
                temp.transform.localPosition = Vector3.zero;
                temp.transform.localRotation = Quaternion.identity;
                temp.transform.localScale = Vector3.one;

                int layer = modelRoot.gameObject.layer;
                var moved = new List<Transform>();
                foreach (Transform child in temp.transform.Cast<Transform>().ToList())
                {
                    child.SetParent(modelRoot, true);
                    moved.Add(child);
                }
                Object.DestroyImmediate(temp);

                int skinCount = 0;
                foreach (Transform t in moved)
                {
                    foreach (Transform x in t.GetComponentsInChildren<Transform>(true))
                    {
                        x.gameObject.layer = layer;
                        foreach (Collider c in x.GetComponents<Collider>()) Object.DestroyImmediate(c);
                        foreach (Rigidbody r in x.GetComponents<Rigidbody>()) Object.DestroyImmediate(r);
                        Animator extra = x.GetComponent<Animator>();
                        if (extra != null && extra != animator) Object.DestroyImmediate(extra);
                    }
                    foreach (SkinnedMeshRenderer skin in t.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        skinCount++;
                        if (material != null)
                            skin.sharedMaterials = Enumerable.Repeat(material, Mathf.Max(1, skin.sharedMaterials.Length)).ToArray();
                        skin.updateWhenOffscreen = false;
                    }
                }

                if (animator != null)
                {
                    if (avatar != null) animator.avatar = avatar;
                    animator.applyRootMotion = false;
                }

                // 무기 자리: 오른손 뼈 아래 handslot.r (+ 왼손 handslot.l)
                Transform newHand = FindHumanBone(modelRoot, avatar, "RightHand") ?? FindDeep(modelRoot, "mixamorig:RightHand");
                if (newHand != null && newHand.Find("handslot.r") == null)
                {
                    var slot = new GameObject("handslot.r").transform;
                    slot.SetParent(newHand, false);
                    slot.gameObject.layer = layer;
                    if (hasOldSlot)
                    {
                        slot.position = newHand.position + modelRoot.TransformVector(slotOffsetInRoot);
                        slot.rotation = modelRoot.rotation * slotRotInRoot;
                    }
                }
                Transform newLeft = FindHumanBone(modelRoot, avatar, "LeftHand") ?? FindDeep(modelRoot, "mixamorig:LeftHand");
                if (newLeft != null && newLeft.Find("handslot.l") == null)
                {
                    var slotL = new GameObject("handslot.l").transform;
                    slotL.SetParent(newLeft, false);
                    slotL.gameObject.layer = layer;
                }

                if (animator != null) animator.Rebind();
                // Rebind는 뼈 위치를 아바타 기본값으로 되돌리므로 반드시 그 뒤에 뼈대를 편다
                FixArmatureScale(modelRoot, avatar, label);

                PrefabUtility.SaveAsPrefabAsset(contents, path);
                return $"- {label}: 모델을 {fbx.name}로 교체 (몸 조각 {skinCount}개, Avatar={(avatar != null ? avatar.name : "없음")})";
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        private const string BakedDir = "Assets/LastTruck/Character/Baked";

        /// <summary>
        /// 블렌더에서 내보낸 FBX는 뼈대 부모(Armature)의 크기가 100이다. Humanoid 애니메이션은 골반(Hips) 위치를
        /// 그 크기를 무시하고 넣기 때문에 몸이 50m 위로 날아가거나 늘어나 보인다.
        /// → 모든 뼈의 크기를 1로 펴고(보이는 위치/방향은 그대로), 메쉬의 바인드포즈와 Humanoid 아바타를 새 뼈대에 맞게 다시 만든다.
        /// 고칠 게 없으면(이미 모든 뼈 크기가 1) false.
        /// </summary>
        private static bool FixArmatureScale(Transform modelRoot, Avatar sourceAvatar, string saveName)
        {
            SkinnedMeshRenderer[] skins = modelRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (skins.Length == 0) return false;

            // 뼈대 = 스킨이 쓰는 뼈 + 그 부모들(모델 루트 아래)
            var boneSet = new HashSet<Transform>();
            foreach (SkinnedMeshRenderer skin in skins)
                foreach (Transform b in skin.bones)
                    for (Transform x = b; x != null && x != modelRoot; x = x.parent) boneSet.Add(x);
            bool needs = boneSet.Any(b => (b.localScale - Vector3.one).sqrMagnitude > 1e-4f);
            if (!needs) return false;

            // 위에서부터 순서대로 (부모 먼저)
            List<Transform> ordered = boneSet.OrderBy(Depth).ToList();
            var oldL2W = new Dictionary<Transform, Matrix4x4>();
            var worldPos = new Dictionary<Transform, Vector3>();
            var worldRot = new Dictionary<Transform, Quaternion>();
            foreach (Transform b in ordered) { oldL2W[b] = b.localToWorldMatrix; worldPos[b] = b.position; worldRot[b] = b.rotation; }

            // 크기를 1로 펴면서 실제 위치/방향은 유지
            foreach (Transform b in ordered)
            {
                b.localScale = Vector3.one;
                b.position = worldPos[b];
                b.rotation = worldRot[b];
            }

            if (!AssetDatabase.IsValidFolder(BakedDir)) AssetDatabase.CreateFolder("Assets/LastTruck/Character", "Baked");

            // 메쉬 바인드포즈 다시 계산: newBind = newW2L * oldL2W * oldBind (지금 자세와 상관없이 같은 모양)
            foreach (SkinnedMeshRenderer skin in skins)
            {
                Mesh src = skin.sharedMesh;
                if (src == null) continue;
                Transform[] bones = skin.bones;
                Matrix4x4[] binds = src.bindposes;
                var newBinds = new Matrix4x4[binds.Length];
                for (int i = 0; i < binds.Length; i++)
                {
                    Transform b = i < bones.Length ? bones[i] : null;
                    newBinds[i] = (b != null && oldL2W.ContainsKey(b)) ? b.worldToLocalMatrix * oldL2W[b] * binds[i] : binds[i];
                }
                Mesh mesh = Object.Instantiate(src);
                mesh.name = saveName + "_" + src.name;
                mesh.bindposes = newBinds;
                string meshPath = $"{BakedDir}/{saveName}_Mesh.asset";
                AssetDatabase.DeleteAsset(meshPath);
                AssetDatabase.CreateAsset(mesh, meshPath);

                // 화면 밖 판정용 범위도 루트 뼈 크기 변화만큼 키운다
                Transform root = skin.rootBone;
                if (root != null && oldL2W.ContainsKey(root))
                {
                    float k = oldL2W[root].lossyScale.x / Mathf.Max(1e-6f, root.lossyScale.x);
                    Bounds bb = skin.localBounds;
                    skin.localBounds = new Bounds(bb.center * k, bb.size * k);
                }
                skin.sharedMesh = mesh;
            }

            // Humanoid 아바타를 새 뼈대로 다시 만든다 (뼈 이름 연결은 원래 아바타 그대로)
            Animator animator = modelRoot.GetComponent<Animator>();
            if (sourceAvatar != null && sourceAvatar.isHuman && animator != null)
            {
                HumanDescription hd = sourceAvatar.humanDescription;
                var skeleton = new List<SkeletonBone>();
                foreach (Transform x in modelRoot.GetComponentsInChildren<Transform>(true))
                {
                    bool isRoot = x == modelRoot; // 루트 위치는 넣지 않는다 (넣으면 그만큼 캐릭터가 떠 보임)
                    skeleton.Add(new SkeletonBone
                    {
                        name = x.name,
                        position = isRoot ? Vector3.zero : x.localPosition,
                        rotation = isRoot ? Quaternion.identity : x.localRotation,
                        scale = x.localScale,
                    });
                }
                hd.skeleton = skeleton.ToArray();
                Avatar avatar = AvatarBuilder.BuildHumanAvatar(modelRoot.gameObject, hd);
                if (avatar != null && avatar.isValid)
                {
                    avatar.name = saveName + "_Avatar";
                    string avatarPath = $"{BakedDir}/{saveName}_Avatar.asset";
                    AssetDatabase.DeleteAsset(avatarPath);
                    AssetDatabase.CreateAsset(avatar, avatarPath);
                    animator.avatar = avatar;
                }
                else
                {
                    Debug.LogWarning($"[CharacterTripoModelTool] {saveName}: 새 아바타를 만들지 못했습니다.");
                }
            }
            return true;
        }

        private static int Depth(Transform t)
        {
            int d = 0;
            for (; t != null; t = t.parent) d++;
            return d;
        }

        /// <summary>원래 FBX의 아바타 (뼈 이름 연결용). 지금 붙은 아바타가 우리가 만든 것이어도 그대로 쓸 수 있다.</summary>
        private static Avatar SourceAvatarFor(Animator animator)
        {
            return animator != null ? animator.avatar : null;
        }

        private static IEnumerable<string> FixTargets => Entries.SelectMany(x => new[] { x.Prefab, x.Network });

        /// <summary>이미 교체된 캐릭터 프리팹들의 Armature 크기 문제를 고친다 (고칠 게 없으면 아무것도 안 함).</summary>
        [MenuItem("LastTruck/Character/캐릭터 Armature 크기 고치기 (몸이 안 보일 때)", priority = 203)]
        public static void FixAllPrefabs()
        {
            var log = new System.Text.StringBuilder();
            foreach (string path in FixTargets)
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null) continue;
                GameObject contents = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    Animator animator = contents.GetComponentInChildren<Animator>(true);
                    if (animator == null) continue;
                    if (FixArmatureScale(animator.transform, SourceAvatarFor(animator), System.IO.Path.GetFileNameWithoutExtension(path)))
                    {
                        PrefabUtility.SaveAsPrefabAsset(contents, path);
                        log.AppendLine("- " + System.IO.Path.GetFileNameWithoutExtension(path));
                    }
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }
            }
            AssetDatabase.SaveAssets();
            Debug.Log(log.Length > 0 ? "[CharacterTripoModelTool] Armature 크기 수정:\n" + log : "[CharacterTripoModelTool] Armature 크기: 고칠 프리팹 없음");
        }

        /// <summary>
        /// 뼈 위치를 메쉬 바인드포즈에서 다시 계산해 되돌린다 (몸은 안 보이고 머리만 보일 때).
        /// 바인드포즈는 "기본 자세에서 뼈가 있던 곳"이므로, 뼈가 쪼그라들어 있어도 원래 자리를 알 수 있다.
        /// </summary>
        private static bool RestoreBonesFromBindposes(Transform modelRoot)
        {
            SkinnedMeshRenderer skin = modelRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(s => s.sharedMesh != null).OrderByDescending(s => s.bones.Length).FirstOrDefault();
            if (skin == null) return false;
            Transform[] bones = skin.bones;
            Matrix4x4[] binds = skin.sharedMesh.bindposes;
            Matrix4x4 meshL2W = skin.transform.localToWorldMatrix;

            var target = new Dictionary<Transform, Matrix4x4>();
            for (int i = 0; i < bones.Length && i < binds.Length; i++)
                if (bones[i] != null) target[bones[i]] = meshL2W * binds[i].inverse;

            bool changed = false;
            foreach (Transform b in target.Keys.OrderBy(Depth))
            {
                Matrix4x4 m = target[b];
                Vector3 pos = m.GetColumn(3);
                if ((b.position - pos).sqrMagnitude > 1e-8f) changed = true;
                b.position = pos;
                b.rotation = m.rotation;
            }
            return changed;
        }

        [MenuItem("LastTruck/Character/캐릭터 뼈대 복구 (머리만 보이고 몸이 안 보일 때)", priority = 204)]
        public static void RestoreAllPrefabs()
        {
            var log = new System.Text.StringBuilder();
            foreach (string path in FixTargets)
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null) continue;
                GameObject contents = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    Animator animator = contents.GetComponentInChildren<Animator>(true);
                    if (animator == null) continue;
                    if (RestoreBonesFromBindposes(animator.transform))
                    {
                        PrefabUtility.SaveAsPrefabAsset(contents, path);
                        log.AppendLine("- " + System.IO.Path.GetFileNameWithoutExtension(path));
                    }
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }
            }
            AssetDatabase.SaveAssets();
            Debug.Log(log.Length > 0 ? "[CharacterTripoModelTool] 뼈대 복구:\n" + log : "[CharacterTripoModelTool] 뼈대 복구: 고칠 프리팹 없음");
        }

        // ───────────────────── 발 높이 맞추기 ─────────────────────
        // 캐릭터의 가장 낮은 곳(발바닥)과 충돌체 바닥 사이 간격을 BlackSmith와 같게 맞춘다.
        // Idle 애니메이션 자세로 재고, 다르면 뼈대 부모(Armature)를 위/아래로 옮긴다 (Humanoid는 Armature 위치를 건드리지 않는다).

        private const string RefSinglePrefab = "Assets/LastTruck/Character/Prefabs/BlackSmith.prefab";
        private const string RefNetworkPrefab = "Assets/LastTruck/Multiplayer/Prefabs/Characters/NetworkPlayer_BlackSmith.prefab";

        private static IEnumerable<(string target, string reference)> FootPairs =>
            Entries.SelectMany(x => new[] { (x.Prefab, RefSinglePrefab), (x.Network, RefNetworkPrefab) });

        // BlackSmith도 새 모델로 바뀌므로, 바꾸기 전에 잰 기준값을 저장해 두고 쓴다 (null이면 그때 BlackSmith를 잰다)
        private static float? s_RefWorldHeight;
        private static float? s_RefGapSingle, s_RefGapNetwork;

        /// <summary>충돌체 바닥(월드 y). CharacterController 또는 CapsuleCollider 기준.</summary>
        private static bool ColliderBottom(GameObject root, out float bottom)
        {
            bottom = 0f;
            var cc = root.GetComponent<CharacterController>();
            if (cc != null)
            {
                bottom = root.transform.TransformPoint(cc.center).y - cc.height * 0.5f * root.transform.lossyScale.y;
                return true;
            }
            var cap = root.GetComponent<CapsuleCollider>();
            if (cap != null)
            {
                bottom = root.transform.TransformPoint(cap.center).y - cap.height * 0.5f * root.transform.lossyScale.y;
                return true;
            }
            return false;
        }

        /// <summary>Idle 자세에서 몸 메쉬의 가장 낮은 점(월드 y). posed = 애니메이션 자세로 잰 경우 true.</summary>
        private static float LowestPoint(GameObject root, out bool posed)
        {
            posed = false;
            Animator animator = root.GetComponentInChildren<Animator>(true);
            if (animator != null && animator.runtimeAnimatorController != null)
            {
                animator.Rebind();
                for (int i = 0; i < 10; i++) animator.Update(0.1f);
                posed = true;
            }
            float min = float.MaxValue;
            var baked = new Mesh();
            foreach (SkinnedMeshRenderer skin in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (skin.sharedMesh == null || !skin.gameObject.activeInHierarchy) continue;
                skin.BakeMesh(baked, true);
                Matrix4x4 m = Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
                foreach (Vector3 v in baked.vertices) min = Mathf.Min(min, m.MultiplyPoint3x4(v).y);
            }
            Object.DestroyImmediate(baked);
            return min == float.MaxValue ? 0f : min;
        }

        private static bool FootGap(string path, out float gap, out bool posed)
        {
            gap = 0f; posed = false;
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null) return false;
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                if (!ColliderBottom(contents, out float bottom)) return false;
                gap = LowestPoint(contents, out posed) - bottom;
                return true;
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        [MenuItem("LastTruck/Character/새 캐릭터 발 높이 맞추기 (BlackSmith 기준)", priority = 205)]
        private static void FixFootHeightsMenu()
        {
            string log = FixFootHeights();
            EditorUtility.DisplayDialog("발 높이 맞추기", log, "확인");
        }

        public static string FixFootHeights()
        {
            var log = new System.Text.StringBuilder();
            foreach (var (target, reference) in FootPairs)
            {
                string name = System.IO.Path.GetFileNameWithoutExtension(target);
                float refGap; bool refPosed = true;
                float? fixedGap = reference == RefNetworkPrefab ? s_RefGapNetwork : s_RefGapSingle;
                if (fixedGap.HasValue) refGap = fixedGap.Value;
                else if (!FootGap(reference, out refGap, out refPosed)) refGap = float.NaN;
                if (float.IsNaN(refGap) || !FootGap(target, out float gap, out bool posed))
                {
                    log.AppendLine($"- {name}: 잴 수 없음 (건너뜀)");
                    continue;
                }
                float diff = gap - refGap; // + 이면 기준보다 떠 있음
                log.AppendLine($"- {name}: 발바닥-바닥 간격 {gap:0.000} (BlackSmith {refGap:0.000}, 차이 {diff:+0.000;-0.000}{(posed && refPosed ? "" : ", 기본 자세로 잼")})");
                if (Mathf.Abs(diff) < 0.01f) continue;
                if (Mathf.Abs(diff) > 0.3f) { log.AppendLine("    측정값이 이상해서 옮기지 않음"); continue; }

                GameObject contents = PrefabUtility.LoadPrefabContents(target);
                try
                {
                    Animator animator = contents.GetComponentInChildren<Animator>(true);
                    Transform hips = animator != null ? (FindHumanBone(animator.transform, animator.avatar, "Hips") ?? FindDeep(animator.transform, "mixamorig:Hips")) : null;
                    Transform armature = hips != null ? hips.parent : null;
                    if (armature == null || armature == animator.transform)
                    {
                        log.AppendLine("    뼈대 부모(Armature)가 없어 옮기지 못함");
                        continue;
                    }
                    // 뼈대 부모와 스킨 메쉬 오브젝트를 같이 옮긴다 (둘의 상대 위치가 그대로라 바인드포즈와도 맞는다)
                    var move = new HashSet<Transform> { armature };
                    foreach (SkinnedMeshRenderer skin in contents.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                        if (!skin.transform.IsChildOf(armature)) move.Add(skin.transform);
                    foreach (Transform tr in move) tr.position -= Vector3.up * diff;
                    PrefabUtility.SaveAsPrefabAsset(contents, target);
                    log.AppendLine($"    → {(diff > 0 ? "내림" : "올림")} {Mathf.Abs(diff):0.000}");
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }
            }
            AssetDatabase.SaveAssets();
            Debug.Log("[CharacterTripoModelTool] 발 높이 맞추기\n" + log);
            return log.ToString();
        }

        // ───────────────────── 캐릭터 10개 한 번에 적용 ─────────────────────
        private const string TenSetupMarker = "Assets/LastTruck/Character/Baked/ten_characters_done.txt";
        private const string PortraitDir = "Assets/LastTruck/Multiplayer/Portraits";
        private const string CatalogAssetPath = "Assets/LastTruck/Multiplayer/Resources/CharacterCatalog.asset";

        /// <summary>
        /// New Folder의 캐릭터 10개를 전부 적용한다.
        ///  1. 바꾸기 전 BlackSmith의 키와 발 높이를 기준값으로 잰다.
        ///  2. 캐릭터 목록(CharacterCatalog)을 10개로 채운다 (Menu 씬 캐릭터 선택에 10개가 보인다).
        ///  3. 싱글 프리팹 10개(+ 이미 있는 NetworkPlayer_)의 모델/셰이더/크기를 바꾼다.
        ///  4. 없는 NetworkPlayer_ 프리팹을 만든다 (네트워크 프리팹 생성 도구) + Fusion 프리팹 테이블.
        ///  5. 발 높이를 기준값에 맞춘다.
        ///  6. 캐릭터 선택 화면 초상화 10장을 새 모델로 찍는다.
        /// </summary>
        [MenuItem("LastTruck/Character/캐릭터 10종 전체 적용 (New Folder)", priority = 201)]
        private static void SetupAllCharactersMenu()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;
            string log = SetupAllCharacters();
            Debug.Log("[CharacterTripoModelTool] 캐릭터 10개 적용\n" + log);
            EditorUtility.DisplayDialog("캐릭터 10개 적용", log.Length > 3000 ? log.Substring(0, 3000) + "\n...(콘솔에 전체 내용)" : log, "확인");
        }

        public static string SetupAllCharacters()
        {
            var log = new System.Text.StringBuilder();
            try
            {
                // 1) 기준값 (아직 예전 BlackSmith일 때만 잰다. 이미 바뀐 뒤 다시 돌리면 저장된 값 사용)
                const string refFile = "Assets/LastTruck/Character/Baked/reference_blacksmith.txt";
                if (System.IO.File.Exists(refFile))
                {
                    string[] v = System.IO.File.ReadAllText(refFile).Split('|');
                    s_RefWorldHeight = float.Parse(v[0], System.Globalization.CultureInfo.InvariantCulture);
                    s_RefGapSingle = float.Parse(v[1], System.Globalization.CultureInfo.InvariantCulture);
                    s_RefGapNetwork = float.Parse(v[2], System.Globalization.CultureInfo.InvariantCulture);
                }
                else
                {
                    GameObject bs = AssetDatabase.LoadAssetAtPath<GameObject>(RefSinglePrefab);
                    s_RefWorldHeight = MeasureBodyHeight(bs) * ModelRootScale(bs);
                    s_RefGapSingle = FootGap(RefSinglePrefab, out float g1, out _) ? g1 : 0f;
                    s_RefGapNetwork = FootGap(RefNetworkPrefab, out float g2, out _) ? g2 : 0f;
                    if (!AssetDatabase.IsValidFolder(BakedDir)) AssetDatabase.CreateFolder("Assets/LastTruck/Character", "Baked");
                    System.IO.File.WriteAllText(refFile, string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "{0}|{1}|{2}", s_RefWorldHeight, s_RefGapSingle, s_RefGapNetwork));
                    AssetDatabase.ImportAsset(refFile);
                }
                log.AppendLine($"[기준: 예전 BlackSmith] 키 {s_RefWorldHeight:0.00}, 발 간격 싱글 {s_RefGapSingle:0.000} / 네트워크 {s_RefGapNetwork:0.000}");

                // 2) 캐릭터 목록 10개
                var catalog = AssetDatabase.LoadAssetAtPath<CharacterCatalog>(CatalogAssetPath);
                var datas = new List<CharacterStatsData>();
                if (catalog != null) datas.AddRange(catalog.Characters.Where(c => c != null));
                foreach (Entry e in Entries)
                {
                    GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(e.Prefab);
                    Character ch = prefab != null ? prefab.GetComponent<Character>() : null;
                    CharacterStatsData data = ch != null ? ch.StatsData : null;
                    if (data == null) { log.AppendLine($"- {System.IO.Path.GetFileNameWithoutExtension(e.Prefab)}: 캐릭터 데이터를 찾지 못함"); continue; }
                    if (data.modelPrefab != prefab) { data.modelPrefab = prefab; EditorUtility.SetDirty(data); }
                    if (!datas.Contains(data)) datas.Add(data);
                }
                if (catalog != null)
                {
                    catalog.EditorSetCharacters(datas);
                    EditorUtility.SetDirty(catalog);
                    log.AppendLine($"- 캐릭터 선택 목록: {datas.Count}개 ({string.Join(", ", datas.Select(d => d.DisplayName))})");
                }
                AssetDatabase.SaveAssets();

                // 3) 모델/셰이더/크기 (싱글 + 이미 있는 네트워크 프리팹)
                log.AppendLine();
                log.Append(Run(Entries));

                // 4) 없는 네트워크 프리팹 만들기 (새 모델이 들어간 싱글 프리팹에서 만든다)
                log.AppendLine();
                log.AppendLine("[네트워크 프리팹]");
                string build = NetworkCharacterBuilder.Build(false);
                log.AppendLine(build.Length > 1200 ? build.Substring(0, 1200) + "..." : build);

                // 5) 발 높이 (새로 만든 네트워크 프리팹 포함)
                RestoreAllPrefabs();
                log.AppendLine();
                log.AppendLine("[발 높이]");
                log.Append(FixFootHeights());

                // 6) 초상화
                log.AppendLine();
                log.AppendLine("[캐릭터 선택 초상화]");
                foreach (CharacterStatsData data in datas)
                {
                    try
                    {
                        Sprite sprite = CapturePortrait(data);
                        if (sprite != null)
                        {
                            data.portrait = sprite;
                            EditorUtility.SetDirty(data);
                            log.AppendLine($"- {data.DisplayName}");
                        }
                    }
                    catch (System.Exception ex)
                    {
                        log.AppendLine($"- {data.DisplayName}: 실패 ({ex.Message})");
                    }
                }
                AssetDatabase.SaveAssets();

                System.IO.File.WriteAllText(TenSetupMarker, log.ToString());
                AssetDatabase.ImportAsset(TenSetupMarker);
            }
            catch (System.Exception ex)
            {
                Debug.LogException(ex);
                log.AppendLine("오류: " + ex.Message);
            }
            finally
            {
                s_RefWorldHeight = null; s_RefGapSingle = null; s_RefGapNetwork = null;
                EditorUtility.ClearProgressBar();
            }
            return log.ToString();
        }

        /// <summary>캐릭터 얼굴 초상화(512x512, 투명 배경)를 찍어 Portraits/이름.png로 저장하고 Sprite로 돌려준다.</summary>
        private const string FeetRevertMarker = "Assets/LastTruck/Character/Baked/feet_v2_reverted.txt";

        /// <summary>잘못 잰 값으로 올렸던 네트워크 프리팹 4개를 원래 높이로 되돌린다 (한 번만).</summary>
        private static string RevertFeetV2()
        {
            var log = new System.Text.StringBuilder();
            var moves = new (string path, float up)[]
            {
                ("Assets/LastTruck/Multiplayer/Prefabs/Characters/NetworkPlayer_BlackSmith.prefab", 0.054f),
                ("Assets/LastTruck/Multiplayer/Prefabs/Characters/NetworkPlayer_Chef.prefab", 0.063f),
                ("Assets/LastTruck/Multiplayer/Prefabs/Characters/NetworkPlayer_Explorer.prefab", 0.056f),
                ("Assets/LastTruck/Multiplayer/Prefabs/Characters/NetworkPlayer_Army.prefab", 0.029f),
            };
            foreach (var (path, up) in moves)
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null) continue;
                GameObject contents = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    Animator animator = contents.GetComponentInChildren<Animator>(true);
                    Transform hips = animator != null ? (FindHumanBone(animator.transform, animator.avatar, "Hips") ?? FindDeep(animator.transform, "mixamorig:Hips")) : null;
                    Transform armature = hips != null ? hips.parent : null;
                    if (armature == null || armature == animator.transform) continue;
                    var move = new HashSet<Transform> { armature };
                    foreach (SkinnedMeshRenderer skin in contents.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                        if (!skin.transform.IsChildOf(armature)) move.Add(skin.transform);
                    foreach (Transform tr in move) tr.position -= Vector3.up * up;
                    PrefabUtility.SaveAsPrefabAsset(contents, path);
                    log.AppendLine($"- {System.IO.Path.GetFileNameWithoutExtension(path)}: 내림 {up:0.000}");
                }
                finally { PrefabUtility.UnloadPrefabContents(contents); }
            }
            AssetDatabase.SaveAssets();
            System.IO.File.WriteAllText(FeetRevertMarker, log.ToString());
            AssetDatabase.ImportAsset(FeetRevertMarker);
            return log.ToString();
        }

        private const string PortraitMarker = "Assets/LastTruck/Character/Baked/portraits_v7.txt";

        [MenuItem("LastTruck/Character/캐릭터 선택 초상화 다시 찍기", priority = 206)]
        private static void RecapturePortraitsMenu()
        {
            EditorPrefs.SetBool(PosedPortraitPrefKey, true);
            EditorUtility.DisplayDialog("초상화", "플레이를 누르면 캐릭터별 애니메이션 마지막 자세로 초상화를 찍고,\n플레이를 끄면 캐릭터 선택 화면에 적용합니다.", "확인");
        }

        public static string RecaptureAllPortraits()
        {
            var log = new System.Text.StringBuilder();
            var catalog = AssetDatabase.LoadAssetAtPath<LastTruck.Networking.CharacterCatalog>("Assets/LastTruck/Multiplayer/Resources/CharacterCatalog.asset");
            if (catalog == null) return "CharacterCatalog를 찾지 못했습니다.";
            foreach (CharacterStatsData data in catalog.Characters)
            {
                if (data == null) continue;
                try
                {
                    Sprite sprite = CapturePortrait(data);
                    if (sprite != null) { data.portrait = sprite; EditorUtility.SetDirty(data); log.AppendLine($"- {data.DisplayName}"); }
                    else log.AppendLine($"- {data.DisplayName}: 건너뜀 (모델 없음)");
                }
                catch (System.Exception ex) { log.AppendLine($"- {data.DisplayName}: 실패 ({ex.Message})"); }
            }
            AssetDatabase.SaveAssets();
            System.IO.File.WriteAllText(PortraitMarker, log.ToString());
            AssetDatabase.ImportAsset(PortraitMarker);
            return log.ToString();
        }

        private class TexData { public Color32[] Px; public int W, H; }

        private static TexData ReadTexture(Texture tex, Dictionary<Texture, TexData> cache)
        {
            if (tex == null) return null;
            if (cache.TryGetValue(tex, out TexData d)) return d;
            RenderTexture tmp = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(tex, tmp);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = tmp;
            var t2 = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
            t2.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
            t2.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(tmp);
            d = new TexData { Px = t2.GetPixels32(), W = tex.width, H = tex.height };
            Object.DestroyImmediate(t2);
            cache[tex] = d;
            return d;
        }

        // 렌더 파이프라인(URP) 영향 없이 직접 그리는 초상화 (메쉬 + 텍스처 + 간단한 조명)
        /// <summary>지금 자세 그대로 캐릭터를 그려서 PNG로 돌려준다 (렌더 파이프라인과 무관한 직접 그리기).</summary>
        /// <summary>초상화 여백: 작을수록 캐릭터가 크게 찍힌다 (1.0 = 위아래 딱 맞음).</summary>
        private const float PortraitFrameScale = 1.18f;

        private static byte[] RenderPortraitPng(GameObject go, bool headshot = false)
        {
            Animator animator = go.GetComponentInChildren<Animator>(true);

            Transform root = animator != null ? animator.transform : go.transform;
            Transform head = animator != null ? (FindHumanBone(root, animator.avatar, "Head") ?? FindDeep(root, "mixamorig:Head")) : null;

            var skins = go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(x => x.sharedMesh != null && x.gameObject.activeInHierarchy).ToList();
            var meshes = new List<(SkinnedMeshRenderer skin, Mesh mesh, Matrix4x4 l2w)>();
            float minY = float.MaxValue, maxY = float.MinValue;
            float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            foreach (SkinnedMeshRenderer skin in skins)
            {
                var m = new Mesh();
                skin.BakeMesh(m, false);
                Matrix4x4 l2w = Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
                foreach (Vector3 v in m.vertices)
                {
                    Vector3 w = l2w.MultiplyPoint3x4(v);
                    minY = Mathf.Min(minY, w.y); maxY = Mathf.Max(maxY, w.y);
                    minX = Mathf.Min(minX, w.x); maxX = Mathf.Max(maxX, w.x);
                    minZ = Mathf.Min(minZ, w.z); maxZ = Mathf.Max(maxZ, w.z);
                }
                meshes.Add((skin, m, l2w));
            }
            if (meshes.Count == 0) return null;
            float height = Mathf.Max(0.1f, maxY - minY);
            float headY = head != null ? head.position.y : minY + height * 0.75f;
            if (headY < minY || headY > maxY) headY = minY + height * 0.75f;
            // 몸 전체의 가운데에 맞춰 화면 정중앙에 오게 한다
            Vector3 focus = new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f);
            // 캐릭터가 화면 높이의 약 85%를 차지하게 (팔을 벌린 자세는 가로 폭 기준)
            float width = Mathf.Max(maxX - minX, maxZ - minZ);
            float frame = Mathf.Max(height, width) * PortraitFrameScale;
            float camLift = 0.04f;

            // 증명사진: 머리 꼭대기부터 상체 절반(어깨와 엉덩이의 가운데)까지만, 얼굴 정면
            if (headshot && head != null && animator != null)
            {
                Transform hips = FindHumanBone(root, animator.avatar, "Hips");
                Transform lArm = FindHumanBone(root, animator.avatar, "LeftUpperArm");
                Transform rArm = FindHumanBone(root, animator.avatar, "RightUpperArm");
                float shoulderY = lArm != null && rArm != null ? (lArm.position.y + rArm.position.y) * 0.5f : headY - height * 0.12f;
                float hipsY = hips != null ? hips.position.y : minY + height * 0.45f;
                float bottom = Mathf.Lerp(shoulderY, hipsY, 0.8f);   // 상체 절반쯤까지 (아기자기한 비율이라 어깨~엉덩이가 짧다)
                float top = maxY;
                float span = Mathf.Max(0.05f, top - bottom);
                top += span * 0.1f;                                   // 머리 위 약간의 여백
                frame = top - bottom;
                Vector3 neck = lArm != null && rArm != null ? (lArm.position + rArm.position) * 0.5f : head.position;
                focus = new Vector3(neck.x, (top + bottom) * 0.5f, neck.z);
                camLift = 0f;
            }

            const float fov = 20f;
            float dist = (frame * 0.5f) / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            Vector3 forward = go.transform.forward;
            Vector3 camPos = focus + forward * dist + Vector3.up * dist * camLift;
            Quaternion camRot = Quaternion.LookRotation(focus - camPos, Vector3.up);
            Matrix4x4 view = Matrix4x4.TRS(camPos, camRot, new Vector3(1, 1, -1)).inverse;
            Matrix4x4 vp = Matrix4x4.Perspective(fov, 1f, 0.01f, 100f) * view;
            Vector3 toLight = (forward + Vector3.up * 0.8f - go.transform.right * 0.4f).normalized;

            const int S = 1024;
            var color = new Color[S * S];
            var depth = new float[S * S];
            for (int i = 0; i < depth.Length; i++) depth[i] = float.MaxValue;
            var cache = new Dictionary<Texture, TexData>();

            foreach (var (skin, mesh, l2w) in meshes)
            {
                Vector3[] verts = mesh.vertices;
                Vector3[] norms = mesh.normals;
                Vector2[] uvs = mesh.uv;
                int n = verts.Length;
                var sx = new float[n]; var sy = new float[n]; var sw = new float[n];
                var wn = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    Vector3 wp = l2w.MultiplyPoint3x4(verts[i]);
                    Vector4 c = vp * new Vector4(wp.x, wp.y, wp.z, 1f);
                    sw[i] = c.w;
                    float iw = c.w > 0.0001f ? 1f / c.w : 0f;
                    sx[i] = (c.x * iw * 0.5f + 0.5f) * S;
                    sy[i] = (c.y * iw * 0.5f + 0.5f) * S;
                    wn[i] = norms.Length == n ? l2w.MultiplyVector(norms[i]).normalized : Vector3.up;
                }
                Material[] mats = skin.sharedMaterials;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    Material mat = mats.Length > 0 ? mats[Mathf.Min(sub, mats.Length - 1)] : null;
                    Color tint = Color.white;
                    Texture tex = null;
                    if (mat != null)
                    {
                        if (mat.HasProperty("_BaseColor")) tint = mat.GetColor("_BaseColor");
                        else if (mat.HasProperty("_Color")) tint = mat.GetColor("_Color");
                        if (mat.HasProperty("_BaseMap")) tex = mat.GetTexture("_BaseMap");
                        if (tex == null) tex = mat.mainTexture;
                    }
                    TexData td = ReadTexture(tex, cache);
                    int[] tris = mesh.GetTriangles(sub);
                    for (int t = 0; t + 2 < tris.Length; t += 3)
                    {
                        int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                        if (sw[a] <= 0.01f || sw[b] <= 0.01f || sw[c] <= 0.01f) continue;
                        float area = (sx[b] - sx[a]) * (sy[c] - sy[a]) - (sx[c] - sx[a]) * (sy[b] - sy[a]);
                        if (Mathf.Abs(area) < 1e-6f) continue;
                        int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(sx[a], Mathf.Min(sx[b], sx[c]))));
                        int x1 = Mathf.Min(S - 1, Mathf.CeilToInt(Mathf.Max(sx[a], Mathf.Max(sx[b], sx[c]))));
                        int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(sy[a], Mathf.Min(sy[b], sy[c]))));
                        int y1 = Mathf.Min(S - 1, Mathf.CeilToInt(Mathf.Max(sy[a], Mathf.Max(sy[b], sy[c]))));
                        if (x0 > x1 || y0 > y1) continue;
                        float inv = 1f / area;
                        for (int py = y0; py <= y1; py++)
                        {
                            float fy = py + 0.5f;
                            for (int px = x0; px <= x1; px++)
                            {
                                float fx = px + 0.5f;
                                float w0 = ((sx[b] - fx) * (sy[c] - fy) - (sx[c] - fx) * (sy[b] - fy)) * inv;
                                float w1 = ((sx[c] - fx) * (sy[a] - fy) - (sx[a] - fx) * (sy[c] - fy)) * inv;
                                float w2 = 1f - w0 - w1;
                                if (w0 < 0f || w1 < 0f || w2 < 0f) continue;
                                float z = w0 * sw[a] + w1 * sw[b] + w2 * sw[c];
                                int idx = py * S + px;
                                if (z >= depth[idx]) continue;
                                depth[idx] = z;
                                Color baseCol = tint;
                                if (td != null && uvs.Length == n)
                                {
                                    float u = w0 * uvs[a].x + w1 * uvs[b].x + w2 * uvs[c].x;
                                    float v = w0 * uvs[a].y + w1 * uvs[b].y + w2 * uvs[c].y;
                                    u -= Mathf.Floor(u); v -= Mathf.Floor(v);
                                    int tx = Mathf.Clamp((int)(u * td.W), 0, td.W - 1);
                                    int ty = Mathf.Clamp((int)(v * td.H), 0, td.H - 1);
                                    baseCol *= (Color)td.Px[ty * td.W + tx];
                                }
                                Vector3 nrm = (wn[a] * w0 + wn[b] * w1 + wn[c] * w2).normalized;
                                float ndl = Mathf.Max(0f, Vector3.Dot(nrm, toLight));
                                float shade = Mathf.Min(1.08f, 0.6f + 0.5f * Mathf.SmoothStep(0f, 1f, ndl));
                                color[idx] = new Color(baseCol.r * shade, baseCol.g * shade, baseCol.b * shade, 1f);
                            }
                        }
                    }
                }
            }

            // 2x2 평균으로 부드럽게 (512)
            const int O = S / 2;
            var outPx = new Color32[O * O];
            for (int y = 0; y < O; y++)
                for (int x = 0; x < O; x++)
                {
                    float r = 0, g = 0, bl = 0, al = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        Color c = color[(y * 2 + (k >> 1)) * S + x * 2 + (k & 1)];
                        r += c.r * c.a; g += c.g * c.a; bl += c.b * c.a; al += c.a;
                    }
                    outPx[y * O + x] = al > 0f ? (Color32)new Color(r / al, g / al, bl / al, al / 4f) : new Color32(0, 0, 0, 0);
                }
            var full = new Texture2D(O, O, TextureFormat.RGBA32, false);
            full.SetPixels32(outPx);
            full.Apply();
            foreach (var entry in meshes) Object.DestroyImmediate(entry.mesh);
            byte[] png = full.EncodeToPNG();
            Object.DestroyImmediate(full);
            return png;
        }

        private static Sprite CapturePortrait(CharacterStatsData data)
        {
            GameObject prefab = data.modelPrefab;
            if (prefab == null) return null;
            if (!System.IO.Directory.Exists(PortraitDir)) System.IO.Directory.CreateDirectory(PortraitDir);

            string prefabPath = AssetDatabase.GetAssetPath(prefab);
            if (string.IsNullOrEmpty(prefabPath)) return null;
            GameObject go = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                byte[] png = RenderPortraitPng(go);
                if (png == null) return null;
                string id = data.name.Replace("CharacterData_", string.Empty);
                string path = $"{PortraitDir}/{id}.png";
                System.IO.File.WriteAllBytes(path, png);
                return ImportPortraitSprite(path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(go);
            }
        }

        private static Sprite ImportPortraitSprite(string path)
        {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            if (importer != null && (importer.textureType != TextureImporterType.Sprite || !importer.alphaIsTransparency))
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.alphaIsTransparency = true;
                importer.SaveAndReimport();
            }
            return AssetDatabase.LoadAssetAtPath<Sprite>(path);
        }


        // ───────────────────── 캐릭터 선택 초상화: 캐릭터별 애니메이션 마지막 자세 ─────────────────────
        // 에디터 정지 상태에서는 Humanoid 자세가 안 나오므로 플레이를 누른 순간 자세를 잡아 찍고, 플레이를 끄면 적용한다.
        private static readonly Dictionary<string, string> PortraitPoseClips = new Dictionary<string, string>
        {
            { "Army", "Ranged_2H_Aiming" },
            { "Boxer", "Melee_Unarmed_Idle" },
            { "Explorer", "Waving" },
            { "Police", "Dodge_Left" },
            { "Miner", "Holding_C" },
            { "Nurse", "Melee_Block" },
            { "Mechanic", "Ranged_1H_Aiming" },
            { "Chef", "Working_C" },
            { "BlackSmith", "Run" },
            { "Scientist", "Fishing_Bite" },
        };
        private const string PosedPortraitMarker = "Assets/LastTruck/Character/Baked/portraits_posed_v5.txt";
        private const string PosedPortraitPrefKey = "LastTruck.CharacterTripoModelTool.PosedPortraitNextPlay";
        private const string PosedPortraitPending = "Library/LastTruck_PosedPortraits.txt";

        private static void OnPlayModeChangedForPortraits(PlayModeStateChange state)
        {
            try
            {
                if (state == PlayModeStateChange.EnteredPlayMode)
                {
                    if (!EditorPrefs.GetBool(PosedPortraitPrefKey, false)) return;
                    EditorPrefs.SetBool(PosedPortraitPrefKey, false);
                    CapturePosedPortraitsInPlayMode();
                }
                else if (state == PlayModeStateChange.EnteredEditMode)
                {
                    if (System.IO.File.Exists(PosedPortraitPending)) ApplyPosedPortraits();
                }
            }
            catch (System.Exception ex) { Debug.LogException(ex); }
        }

        private static void CapturePosedPortraitsInPlayMode()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LastTruck.Networking.CharacterCatalog>("Assets/LastTruck/Multiplayer/Resources/CharacterCatalog.asset");
            if (catalog == null) return;
            if (!System.IO.Directory.Exists(PortraitDir)) System.IO.Directory.CreateDirectory(PortraitDir);
            if (UseGameShaderPortraits) BackupNoShaderPortraitsOnce();
            var pending = new System.Text.StringBuilder();
            foreach (CharacterStatsData data in catalog.Characters)
            {
                if (data == null || data.modelPrefab == null) continue;
                string id = data.name.Replace("CharacterData_", string.Empty);
                PortraitPoseClips.TryGetValue(id, out string clipName);
                AnimationClip clip = string.IsNullOrEmpty(clipName) ? null : FindPoseClip(clipName, data.modelPrefab);
                byte[] png = RenderPosedPortrait(data.modelPrefab, clip);
                if (png == null) { pending.AppendLine($"{id}|-|실패"); continue; }
                System.IO.File.WriteAllBytes($"{PortraitDir}/{id}.png", png);
                string clipInfo = clip != null ? $"{clip.name} ({AssetDatabase.GetAssetPath(clip)})" : $"{clipName} 못 찾음 → 기본 자세";
                pending.AppendLine($"{id}|ok|{clipInfo} [{s_LastPortraitMethod}]");
            }
            System.IO.File.WriteAllText(PosedPortraitPending, pending.ToString());
        }

        /// <summary>프리팹을 화면 밖에 복사해서 클립의 마지막 프레임 자세를 잡고 그린다 (플레이 모드 전용).</summary>
        private static byte[] RenderPosedPortrait(GameObject prefab, AnimationClip clip, bool headshot = false, float clipTime01 = 1f)
        {
            var holder = new GameObject("PortraitProbe");
            holder.SetActive(false);
            try
            {
                GameObject probe = Object.Instantiate(prefab, holder.transform);
                probe.transform.localPosition = Vector3.zero;
                probe.transform.localRotation = Quaternion.identity;

                bool logOn = Debug.unityLogger.logEnabled;
                Debug.unityLogger.logEnabled = false;
                try
                {
                    for (int pass = 0; pass < 4; pass++)
                        foreach (MonoBehaviour mb in probe.GetComponentsInChildren<MonoBehaviour>(true))
                            if (mb != null) Object.DestroyImmediate(mb);
                    foreach (Collider c in probe.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
                    foreach (Rigidbody rb in probe.GetComponentsInChildren<Rigidbody>(true)) Object.DestroyImmediate(rb);
                }
                finally { Debug.unityLogger.logEnabled = logOn; }

                holder.SetActive(true);
                Animator animator = probe.GetComponentInChildren<Animator>(true);
                if (animator == null) return null;
                animator.applyRootMotion = false;
                animator.Rebind();

                if (clip != null)
                {
                    AnimationClipPlayable playable = AnimationPlayableUtilities.PlayClip(animator, clip, out PlayableGraph graph);
                    try
                    {
                        graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                        playable.SetApplyFootIK(false);
                        playable.SetTime(Mathf.Clamp(clip.length * clipTime01, 0f, Mathf.Max(0f, clip.length - 0.001f))); // 기본: 마지막 자세
                        graph.Evaluate(0f);
                    }
                    finally { graph.Destroy(); }
                }
                else
                {
                    for (int i = 0; i < 10; i++) animator.Update(0.1f);
                }
                if (headshot)
                {
                    s_LastPortraitMethod = "직접 그리기 (증명사진)";
                    return RenderPortraitPng(probe, true);
                }
                if (UseGameShaderPortraits)
                {
                    byte[] shaded = RenderPortraitWithCamera(probe);
                    if (shaded != null) { s_LastPortraitMethod = "게임 셰이더"; return shaded; }
                    s_LastPortraitMethod = "직접 그리기 (카메라 촬영 실패)";
                }
                else s_LastPortraitMethod = "직접 그리기";
                return RenderPortraitPng(probe);
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        /// <summary>이름이 정확히 같은 Humanoid 클립을 찾는다 (Rig_Medium 우선). 없으면 애니메이터 상태 이름으로 찾는다.</summary>
        private static AnimationClip FindPoseClip(string clipName, GameObject prefab)
        {
            AnimationClip best = null;
            int bestScore = int.MinValue;
            foreach (string guid in AssetDatabase.FindAssets(clipName + " t:AnimationClip"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                foreach (Object obj in AssetDatabase.LoadAllAssetsAtPath(path))
                {
                    if (!(obj is AnimationClip c) || c.name.StartsWith("__preview__")) continue;
                    if (!string.Equals(c.name, clipName, System.StringComparison.OrdinalIgnoreCase)) continue;
                    int score = (c.isHumanMotion ? 100 : 0) + (path.Contains("Rig_Medium") ? 10 : 0) + (path.EndsWith(".anim") ? 1 : 0);
                    if (score > bestScore) { best = c; bestScore = score; }
                }
            }
            if (best != null) return best;

            // 애니메이터 상태 이름으로 찾기 (예: "Run" 상태)
            Animator animator = prefab.GetComponentInChildren<Animator>(true);
            var controller = animator != null ? animator.runtimeAnimatorController as UnityEditor.Animations.AnimatorController : null;
            if (controller != null)
            {
                foreach (var layer in controller.layers)
                {
                    AnimationClip found = FindStateClip(layer.stateMachine, clipName);
                    if (found != null) return found;
                }
            }
            if (string.Equals(clipName, "Run", System.StringComparison.OrdinalIgnoreCase))
                return FindPoseClip("Running_A", prefab);
            return null;
        }

        private static AnimationClip FindStateClip(UnityEditor.Animations.AnimatorStateMachine sm, string stateName)
        {
            if (sm == null) return null;
            foreach (var cs in sm.states)
            {
                if (cs.state == null || !string.Equals(cs.state.name, stateName, System.StringComparison.OrdinalIgnoreCase)) continue;
                if (cs.state.motion is AnimationClip clip) return clip;
                if (cs.state.motion is UnityEditor.Animations.BlendTree tree)
                    foreach (var child in tree.children)
                        if (child.motion is AnimationClip childClip) return childClip;
            }
            foreach (var child in sm.stateMachines)
            {
                AnimationClip found = FindStateClip(child.stateMachine, stateName);
                if (found != null) return found;
            }
            return null;
        }

        private static void ApplyPosedPortraits()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LastTruck.Networking.CharacterCatalog>("Assets/LastTruck/Multiplayer/Resources/CharacterCatalog.asset");
            string[] lines = System.IO.File.ReadAllLines(PosedPortraitPending);
            System.IO.File.Delete(PosedPortraitPending);
            var log = new System.Text.StringBuilder();
            foreach (string line in lines)
            {
                string[] v = line.Split('|');
                if (v.Length < 3) continue;
                log.AppendLine($"- {v[0]}: {v[2]}");
                if (v[1] != "ok" || catalog == null) continue;
                CharacterStatsData data = catalog.Characters.FirstOrDefault(d => d != null && d.name == "CharacterData_" + v[0]);
                Sprite sprite = ImportPortraitSprite($"{PortraitDir}/{v[0]}.png");
                if (data != null && sprite != null) { data.portrait = sprite; EditorUtility.SetDirty(data); }
            }
            AssetDatabase.SaveAssets();
            System.IO.File.WriteAllText(PosedPortraitMarker, log.ToString());
            AssetDatabase.ImportAsset(PosedPortraitMarker);
            Debug.Log("[CharacterTripoModelTool] 캐릭터 선택 초상화 (애니메이션 자세)\n" + log);
        }


        // ───────────── 증명사진 (대기방 슬롯, 간호사 기절 알림): Idle 자세, 머리 + 상체 절반 ─────────────
        // 저장 위치: Resources/Headshots/{캐릭터ID}.png → 게임에서 CharacterCatalog.GetHeadshot()으로 불러온다.
        private const string HeadshotDir = "Assets/LastTruck/Multiplayer/Resources/Headshots";
        private const string HeadshotMarker = "Assets/LastTruck/Character/Baked/headshots_v2.txt";
        private const string HeadshotPrefKey = "LastTruck.CharacterTripoModelTool.HeadshotNextPlay";
        private const string HeadshotPending = "Library/LastTruck_Headshots.txt";

        [MenuItem("LastTruck/Character/증명사진 다시 찍기 (다음 플레이 때)", priority = 210)]
        private static void RecaptureHeadshotsMenu()
        {
            EditorPrefs.SetBool(HeadshotPrefKey, true);
            EditorUtility.DisplayDialog("증명사진", "플레이를 한 번 눌렀다가 끄면 캐릭터 증명사진(Idle 자세, 상반신)을 다시 찍어 적용합니다.", "확인");
        }

        private static void OnPlayModeChangedForHeadshots(PlayModeStateChange state)
        {
            try
            {
                if (state == PlayModeStateChange.EnteredPlayMode)
                {
                    if (!EditorPrefs.GetBool(HeadshotPrefKey, false)) return;
                    EditorPrefs.SetBool(HeadshotPrefKey, false);
                    CaptureHeadshotsInPlayMode();
                }
                else if (state == PlayModeStateChange.EnteredEditMode)
                {
                    if (System.IO.File.Exists(HeadshotPending)) ApplyHeadshots();
                }
            }
            catch (System.Exception ex) { Debug.LogException(ex); }
        }

        private static void CaptureHeadshotsInPlayMode()
        {
            var catalog = AssetDatabase.LoadAssetAtPath<LastTruck.Networking.CharacterCatalog>(CatalogAssetPath);
            if (catalog == null) return;
            if (!System.IO.Directory.Exists(HeadshotDir)) System.IO.Directory.CreateDirectory(HeadshotDir);
            var pending = new System.Text.StringBuilder();
            foreach (CharacterStatsData data in catalog.Characters)
            {
                if (data == null || data.modelPrefab == null) continue;
                string id = data.name.Replace("CharacterData_", string.Empty);
                AnimationClip clip = FindIdleClip(data.modelPrefab);
                byte[] png = RenderPosedPortrait(data.modelPrefab, clip, true, 0f);
                if (png == null) { pending.AppendLine($"{id}|-|실패"); continue; }
                System.IO.File.WriteAllBytes($"{HeadshotDir}/{id}.png", png);
                pending.AppendLine($"{id}|ok|{(clip != null ? clip.name : "Idle 못 찾음 → 기본 자세")}");
            }
            System.IO.File.WriteAllText(HeadshotPending, pending.ToString());
        }

        /// <summary>게임에서 서 있을 때 쓰는 자세: 애니메이터 기본 상태(블렌드 트리면 첫 번째 = 멈춰 있을 때). 없으면 "Idle" 클립.</summary>
        private static AnimationClip FindIdleClip(GameObject prefab)
        {
            Animator animator = prefab.GetComponentInChildren<Animator>(true);
            RuntimeAnimatorController rac = animator != null ? animator.runtimeAnimatorController : null;
            var over = rac as AnimatorOverrideController;
            var controller = (over != null ? over.runtimeAnimatorController : rac) as UnityEditor.Animations.AnimatorController;
            AnimationClip clip = null;
            if (controller != null && controller.layers.Length > 0)
            {
                var sm = controller.layers[0].stateMachine;
                var st = sm != null ? sm.defaultState : null;
                if (st != null)
                {
                    if (st.motion is AnimationClip c) clip = c;
                    else if (st.motion is UnityEditor.Animations.BlendTree tree && tree.children.Length > 0)
                        clip = tree.children.OrderBy(ch => ch.threshold).First().motion as AnimationClip;
                }
            }
            if (clip != null && over != null && over[clip] != null) clip = over[clip];
            if (clip != null && clip.name.IndexOf("idle", System.StringComparison.OrdinalIgnoreCase) >= 0) return clip;
            return FindPoseClip("Idle", prefab) ?? FindPoseClip("Idle_A", prefab) ?? clip;
        }

        private static void ApplyHeadshots()
        {
            string[] lines = System.IO.File.ReadAllLines(HeadshotPending);
            System.IO.File.Delete(HeadshotPending);
            var log = new System.Text.StringBuilder();
            foreach (string line in lines)
            {
                string[] v = line.Split('|');
                if (v.Length < 3) continue;
                log.AppendLine($"- {v[0]}: {v[2]}");
                if (v[1] == "ok") ImportPortraitSprite($"{HeadshotDir}/{v[0]}.png");
            }
            if (!AssetDatabase.IsValidFolder(BakedDir)) AssetDatabase.CreateFolder("Assets/LastTruck/Character", "Baked");
            System.IO.File.WriteAllText(HeadshotMarker, log.ToString());
            AssetDatabase.ImportAsset(HeadshotMarker);
            Debug.Log("[CharacterTripoModelTool] 증명사진 (Idle, 상반신)\n" + log);
        }


        // ───────────── 초상화: 게임 셰이더 버전 / 셰이더 적용 전(직접 그리기) 버전 ─────────────
        // 기본값: 셰이더 적용 전(직접 그리기). 메뉴 "게임 셰이더 버전으로 다시 찍기"를 누르면 셰이더 버전으로 찍는다.
        private const string UseGameShaderPrefKey = "LastTruck.CharacterTripoModelTool.PortraitGameShader.v2";
        private static bool UseGameShaderPortraits => EditorPrefs.GetBool(UseGameShaderPrefKey, false);
        private const string PortraitBackupDir = "Assets/LastTruck/Multiplayer/Portraits_NoShader~"; // ~ 폴더는 유니티가 읽지 않음 (백업 전용)
        private static string s_LastPortraitMethod = "";

        [MenuItem("LastTruck/Character/초상화 - 게임 셰이더 버전으로 다시 찍기", priority = 208)]
        private static void PortraitShaderOnMenu()
        {
            EditorPrefs.SetBool(UseGameShaderPrefKey, true);
            EditorPrefs.SetBool(PosedPortraitPrefKey, true);
            EditorUtility.DisplayDialog("초상화", "플레이를 한 번 켰다 끄면 게임 셰이더가 적용된 초상화로 바뀝니다.", "확인");
        }

        [MenuItem("LastTruck/Character/초상화 - 셰이더 적용 전으로 되돌리기", priority = 209)]
        private static void PortraitShaderOffMenu()
        {
            EditorPrefs.SetBool(UseGameShaderPrefKey, false);
            string log = RestoreNoShaderPortraits();
            EditorUtility.DisplayDialog("초상화", log, "확인");
        }

        /// <summary>셰이더 적용 전 초상화를 처음 한 번만 백업해 둔다.</summary>
        private static void BackupNoShaderPortraitsOnce()
        {
            if (System.IO.Directory.Exists(PortraitBackupDir)) return;
            if (!System.IO.Directory.Exists(PortraitDir)) return;
            System.IO.Directory.CreateDirectory(PortraitBackupDir);
            foreach (string f in System.IO.Directory.GetFiles(PortraitDir, "*.png"))
                System.IO.File.Copy(f, System.IO.Path.Combine(PortraitBackupDir, System.IO.Path.GetFileName(f)), true);
        }

        /// <summary>백업해 둔 셰이더 적용 전 초상화로 되돌린다.</summary>
        public static string RestoreNoShaderPortraits()
        {
            if (!System.IO.Directory.Exists(PortraitBackupDir)) return "백업이 없습니다 (" + PortraitBackupDir + ")";
            var catalog = AssetDatabase.LoadAssetAtPath<LastTruck.Networking.CharacterCatalog>("Assets/LastTruck/Multiplayer/Resources/CharacterCatalog.asset");
            var log = new System.Text.StringBuilder("셰이더 적용 전 초상화로 되돌렸습니다.\n");
            foreach (string f in System.IO.Directory.GetFiles(PortraitBackupDir, "*.png"))
            {
                string id = System.IO.Path.GetFileNameWithoutExtension(f);
                string path = $"{PortraitDir}/{id}.png";
                System.IO.File.Copy(f, path, true);
                Sprite sprite = ImportPortraitSprite(path);
                CharacterStatsData data = catalog != null ? catalog.Characters.FirstOrDefault(d => d != null && d.name == "CharacterData_" + id) : null;
                if (data != null && sprite != null) { data.portrait = sprite; EditorUtility.SetDirty(data); }
                log.AppendLine("- " + id);
            }
            AssetDatabase.SaveAssets();
            return log.ToString();
        }

        /// <summary>
        /// 플레이 모드 전용: 실제 카메라(URP)로 찍어서 게임과 같은 셰이더로 보이게 한다.
        /// 배경을 검정/흰색으로 두 번 찍어 차이로 투명도를 구한다 (URP가 알파를 버려도 투명 배경이 나옴).
        /// 실패하면 null → 직접 그리기 방식으로 대신 찍는다.
        /// </summary>
        private static byte[] RenderPortraitWithCamera(GameObject go)
        {
            const int layer = 31;
            var skins = go.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(x => x.sharedMesh != null && x.gameObject.activeInHierarchy).ToList();
            if (skins.Count == 0) return null;

            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
            var baked = new Mesh();
            foreach (SkinnedMeshRenderer skin in skins)
            {
                skin.BakeMesh(baked, false);
                Matrix4x4 l2w = Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
                foreach (Vector3 v in baked.vertices)
                {
                    Vector3 w = l2w.MultiplyPoint3x4(v);
                    minX = Mathf.Min(minX, w.x); maxX = Mathf.Max(maxX, w.x);
                    minY = Mathf.Min(minY, w.y); maxY = Mathf.Max(maxY, w.y);
                    minZ = Mathf.Min(minZ, w.z); maxZ = Mathf.Max(maxZ, w.z);
                }
            }
            Object.DestroyImmediate(baked);
            float height = Mathf.Max(0.1f, maxY - minY);
            float width = Mathf.Max(maxX - minX, maxZ - minZ);
            Vector3 focus = new Vector3((minX + maxX) * 0.5f, (minY + maxY) * 0.5f, (minZ + maxZ) * 0.5f);
            float frame = Mathf.Max(height, width) * PortraitFrameScale;
            const float fov = 20f;
            float dist = (frame * 0.5f) / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            Vector3 forward = go.transform.forward;
            Vector3 camPos = focus + forward * dist + Vector3.up * dist * 0.04f;
            Vector3 toLight = (forward + Vector3.up * 0.8f - go.transform.right * 0.4f).normalized;

            foreach (Transform t in go.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;

            var camGo = new GameObject("PortraitCamera");
            var lightGo = new GameObject("PortraitLight");
            const int S = 1024;
            var rt = new RenderTexture(S, S, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { antiAliasing = 4 };
            var disabledLights = new List<Light>();
            Light oldSun = RenderSettings.sun;
            RenderTexture prevActive = RenderTexture.active;
            try
            {
                Camera cam = camGo.AddComponent<Camera>();
                cam.enabled = false;
                cam.fieldOfView = fov;
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = 100f;
                cam.cullingMask = 1 << layer;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.allowHDR = false;
                cam.transform.SetPositionAndRotation(camPos, Quaternion.LookRotation(focus - camPos, Vector3.up));
                cam.targetTexture = rt;

                Light key = lightGo.AddComponent<Light>();
                key.type = LightType.Directional;
                key.intensity = 1.1f;
                key.color = Color.white;
                key.shadows = LightShadows.None;
                key.cullingMask = 1 << layer;
                key.transform.rotation = Quaternion.LookRotation(-toLight);

                // 씬 조명은 잠깐 끄고 초상화용 조명만 쓴다 (씬마다 밝기가 달라지지 않게)
                foreach (Light l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l != key && l.enabled) { l.enabled = false; disabledLights.Add(l); }
                RenderSettings.sun = key;

                Color32[] onBlack = RenderOnce(cam, rt, Color.black);
                Color32[] onWhite = RenderOnce(cam, rt, Color.white);
                if (onBlack == null || onWhite == null) return null;

                const int O = S / 2;
                var outPx = new Color32[O * O];
                int opaque = 0;
                for (int y = 0; y < O; y++)
                    for (int x = 0; x < O; x++)
                    {
                        float r = 0, g = 0, b = 0, a = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            int i = (y * 2 + (k >> 1)) * S + x * 2 + (k & 1);
                            Color cb = onBlack[i], cw = onWhite[i];
                            float alpha = 1f - Mathf.Max(cw.r - cb.r, Mathf.Max(cw.g - cb.g, cw.b - cb.b));
                            alpha = Mathf.Clamp01(alpha);
                            r += cb.r; g += cb.g; b += cb.b; a += alpha; // 검정 배경 색 = 색 × 알파 (미리 곱해진 값)
                        }
                        if (a > 0.004f)
                        {
                            outPx[y * O + x] = new Color(Mathf.Clamp01(r / a), Mathf.Clamp01(g / a), Mathf.Clamp01(b / a), a / 4f);
                            if (a / 4f > 0.5f) opaque++;
                        }
                        else outPx[y * O + x] = new Color32(0, 0, 0, 0);
                    }
                if (opaque < 500) return null; // 아무것도 안 찍힘 → 실패

                var tex = new Texture2D(O, O, TextureFormat.RGBA32, false);
                tex.SetPixels32(outPx);
                tex.Apply();
                byte[] png = tex.EncodeToPNG();
                Object.DestroyImmediate(tex);
                return png;
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning("[CharacterTripoModelTool] 카메라 초상화 실패: " + ex.Message);
                return null;
            }
            finally
            {
                foreach (Light l in disabledLights) if (l != null) l.enabled = true;
                RenderSettings.sun = oldSun;
                RenderTexture.active = prevActive;
                rt.Release();
                Object.DestroyImmediate(rt);
                Object.DestroyImmediate(camGo);
                Object.DestroyImmediate(lightGo);
            }
        }

        private static Color32[] RenderOnce(Camera cam, RenderTexture rt, Color background)
        {
            cam.backgroundColor = new Color(background.r, background.g, background.b, 0f);
            cam.Render();
            RenderTexture.active = rt;
            var t = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            t.Apply();
            Color32[] px = t.GetPixels32();
            Object.DestroyImmediate(t);
            return px;
        }

        // ───────────────────── 발 높이: 플레이 모드에서 재기 ─────────────────────
        // 에디터(정지 상태)에서는 Humanoid 애니메이션 자세가 제대로 안 나와서 잰 값이 틀린다.
        // 그래서 플레이를 누르는 순간 실제 Idle 자세로 재고, 플레이를 끄면 그 값으로 고친다 (한 번만).
        // 기준: 이미 바닥에 잘 서 있는 네트워크 캐릭터 4개(Army, BlackSmith, Chef, Explorer)의 평균.
        private static readonly string[] FeetRefIds = { "Army", "BlackSmith", "Chef", "Explorer" };
        private static readonly string[] FeetFixIds = { "Boxer", "Miner", "Nurse", "Police", "Mechanic", "Scientist" };
        private const string FeetPlayMeasureFile = "Library/LastTruck_FeetPlayMeasure.txt";
        private const string FeetPlayDoneMarker = "Assets/LastTruck/Character/Baked/feet_play_fixed.txt";
        private const string FeetPlayCheckLog = "Assets/LastTruck/Character/Baked/feet_play_check.txt";
        private static string NetPrefabPath(string id) => $"Assets/LastTruck/Multiplayer/Prefabs/Characters/NetworkPlayer_{id}.prefab";

        private static void OnPlayModeChangedForFeet(PlayModeStateChange state)
        {
            try
            {
                if (state == PlayModeStateChange.EnteredPlayMode)
                {
                    // 평소에는 재지 않는다 (메뉴에서 켜거나 고친 직후 한 번만)
                    if (!EditorPrefs.GetBool(MeasureFeetPrefKey, false)) return;
                    EditorPrefs.SetBool(MeasureFeetPrefKey, false);
                    var sb = new System.Text.StringBuilder();
                    foreach (string id in FeetRefIds.Concat(FeetFixIds))
                    {
                        if (PlayModeFootGap(NetPrefabPath(id), out float gap, out float hipsY))
                            sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}|{1}|{2}", id, gap, hipsY));
                    }
                    foreach (string id in FeetRefIds.Concat(FeetFixIds))
                    {
                        if (PlayModeFootGap($"Assets/LastTruck/Character/Prefabs/{id}.prefab", out float gap, out float hipsY))
                            sb.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture, "single_{0}|{1}|{2}", id, gap, hipsY));
                    }
                    System.IO.File.WriteAllText(FeetPlayMeasureFile, sb.ToString());
                    // 확인용 기록 (고친 뒤에도 플레이할 때마다 갱신)
                    System.IO.File.WriteAllText(FeetPlayCheckLog, sb.ToString());
                }
                else if (state == PlayModeStateChange.EnteredEditMode)
                {
                    if (System.IO.File.Exists(FeetPlayDoneMarker) || !System.IO.File.Exists(FeetPlayMeasureFile)) return;
                    string log = ApplyPlayModeFeet();
                    Debug.Log("[CharacterTripoModelTool] 발 높이 (플레이 모드 측정)\n" + log);
                }
            }
            catch (System.Exception ex) { Debug.LogException(ex); }
        }

        /// <summary>플레이 모드 전용: 프리팹을 화면 밖에 복사해 Idle 자세로 만든 뒤 발바닥과 충돌체 바닥의 간격을 잰다.</summary>
        private static bool PlayModeFootGap(string path, out float gap, out float hipsY)
        {
            gap = 0f; hipsY = 0f;
            GameObject asset = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (asset == null || !ColliderBottom(asset, out float bottom)) return false;
            float bottomLocal = bottom - asset.transform.position.y;

            var holder = new GameObject("FootProbe");
            holder.SetActive(false);
            holder.transform.position = new Vector3(0f, -500f, 0f);
            try
            {
                GameObject probe = Object.Instantiate(asset, holder.transform);
                probe.transform.localPosition = Vector3.zero;
                probe.transform.localRotation = Quaternion.identity;

                // 게임 스크립트/네트워크/충돌체는 깨우기 전에 지운다 (모델과 애니메이터만 남김)
                bool logOn = Debug.unityLogger.logEnabled;
                Debug.unityLogger.logEnabled = false;
                try
                {
                    for (int pass = 0; pass < 4; pass++)
                        foreach (MonoBehaviour mb in probe.GetComponentsInChildren<MonoBehaviour>(true))
                            if (mb != null) Object.DestroyImmediate(mb);
                    foreach (Collider c in probe.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
                    foreach (Rigidbody rb in probe.GetComponentsInChildren<Rigidbody>(true)) Object.DestroyImmediate(rb);
                }
                finally { Debug.unityLogger.logEnabled = logOn; }

                holder.SetActive(true);
                Animator animator = probe.GetComponentInChildren<Animator>(true);
                if (animator == null) return false;
                animator.Rebind();
                for (int i = 0; i < 10; i++) animator.Update(0.1f);

                Transform hips = FindHumanBone(animator.transform, animator.avatar, "Hips") ?? FindDeep(animator.transform, "mixamorig:Hips");
                if (hips != null) hipsY = hips.position.y - probe.transform.position.y;

                float min = float.MaxValue;
                var baked = new Mesh();
                foreach (SkinnedMeshRenderer skin in probe.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (skin.sharedMesh == null || !skin.gameObject.activeInHierarchy) continue;
                    skin.BakeMesh(baked, false);
                    Matrix4x4 m = Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one);
                    foreach (Vector3 v in baked.vertices) min = Mathf.Min(min, m.MultiplyPoint3x4(v).y);
                }
                Object.DestroyImmediate(baked);
                if (min == float.MaxValue) return false;
                gap = (min - probe.transform.position.y) - bottomLocal;
                return true;
            }
            finally
            {
                Object.DestroyImmediate(holder);
            }
        }

        private static string ApplyPlayModeFeet()
        {
            var gaps = new Dictionary<string, float>();
            foreach (string line in System.IO.File.ReadAllLines(FeetPlayMeasureFile))
            {
                string[] v = line.Split('|');
                if (v.Length < 2) continue;
                gaps[v[0]] = float.Parse(v[1], System.Globalization.CultureInfo.InvariantCulture);
            }
            var log = new System.Text.StringBuilder();
            var refs = FeetRefIds.Where(gaps.ContainsKey).Select(id => gaps[id]).ToList();
            if (refs.Count == 0) return "기준 캐릭터를 잴 수 없어 건너뜀";
            float target = refs.Average();
            log.AppendLine($"기준(잘 서 있는 4개) 평균 간격 {target:0.000}  [" + string.Join(", ", FeetRefIds.Where(gaps.ContainsKey).Select(id => $"{id} {gaps[id]:0.000}")) + "]");

            foreach (string id in FeetFixIds)
            {
                if (!gaps.TryGetValue(id, out float gap)) { log.AppendLine($"- {id}: 잴 수 없음"); continue; }
                float diff = gap - target; // + 면 떠 있음
                log.Append($"- {id}: 간격 {gap:0.000}, 차이 {diff:+0.000;-0.000}");
                if (Mathf.Abs(diff) < 0.005f) { log.AppendLine(" (그대로)"); continue; }
                if (Mathf.Abs(diff) > 1.5f) { log.AppendLine(" (값이 이상해서 건너뜀)"); continue; }
                log.AppendLine(MoveModelVertical(NetPrefabPath(id), -diff) ? $" → {(diff > 0 ? "내림" : "올림")} {Mathf.Abs(diff):0.000}" : " (옮기지 못함)");
            }
            AssetDatabase.SaveAssets();
            System.IO.File.WriteAllText(FeetPlayDoneMarker, log.ToString());
            AssetDatabase.ImportAsset(FeetPlayDoneMarker);
            return log.ToString();
        }

        /// <summary>뼈대 부모(Armature)와 스킨 메쉬 오브젝트를 같이 위/아래로 옮긴다.</summary>
        private static bool MoveModelVertical(string path, float up)
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null) return false;
            GameObject contents = PrefabUtility.LoadPrefabContents(path);
            try
            {
                Animator animator = contents.GetComponentInChildren<Animator>(true);
                Transform hips = animator != null ? (FindHumanBone(animator.transform, animator.avatar, "Hips") ?? FindDeep(animator.transform, "mixamorig:Hips")) : null;
                Transform armature = hips != null ? hips.parent : null;
                if (armature == null || armature == animator.transform) return false;
                var move = new HashSet<Transform> { armature };
                foreach (SkinnedMeshRenderer skin in contents.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    if (!skin.transform.IsChildOf(armature)) move.Add(skin.transform);
                foreach (Transform tr in move) tr.position += Vector3.up * up;
                PrefabUtility.SaveAsPrefabAsset(contents, path);
                return true;
            }
            finally { PrefabUtility.UnloadPrefabContents(contents); }
        }


        // ───────────────────── 떠 있는 네트워크 캐릭터 6개 아바타 고치기 ─────────────────────
        private const string AvatarFixMarker = "Assets/LastTruck/Character/Baked/avatar_fix_v1.txt";

        /// <summary>
        /// Boxer/Miner/Nurse/Police/Mechanic/Scientist 네트워크 프리팹은 싱글 프리팹의 아바타를 같이 쓰는데,
        /// 그 아바타에 싱글 프리팹 루트의 월드 위치(높이 약 1.4m)가 들어가 있어서 캐릭터가 공중에 떴다.
        /// 1) 잘못 옮겼던 Armature(-1.29m)를 원래대로 되돌리고 2) 루트를 원점으로 둔 새 아바타를 만들어 붙인다.
        /// </summary>
        private static string FixFloatingNetworkAvatars()
        {
            var log = new System.Text.StringBuilder();
            try
            {
                // 1) 되돌리기: 플레이 모드 측정값으로 옮겼던 만큼 정확히 다시 올린다
                if (System.IO.File.Exists(FeetPlayDoneMarker) && System.IO.File.Exists(FeetPlayMeasureFile))
                {
                    var gaps = new Dictionary<string, float>();
                    foreach (string line in System.IO.File.ReadAllLines(FeetPlayMeasureFile))
                    {
                        string[] v = line.Split('|');
                        if (v.Length >= 2) gaps[v[0]] = float.Parse(v[1], System.Globalization.CultureInfo.InvariantCulture);
                    }
                    var refs = FeetRefIds.Where(gaps.ContainsKey).Select(id => gaps[id]).ToList();
                    if (refs.Count > 0)
                    {
                        float target = refs.Average();
                        foreach (string id in FeetFixIds)
                        {
                            if (!gaps.TryGetValue(id, out float gap)) continue;
                            float diff = gap - target;
                            if (Mathf.Abs(diff) < 0.005f || Mathf.Abs(diff) > 1.5f) continue;
                            if (MoveModelVertical(NetPrefabPath(id), diff)) log.AppendLine($"- {id}: Armature 원래대로 (올림 {diff:0.000})");
                        }
                    }
                }

                // 2) 아바타 다시 만들기 (루트 원점)
                foreach (string id in FeetFixIds)
                {
                    string path = NetPrefabPath(id);
                    if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null) continue;
                    GameObject contents = PrefabUtility.LoadPrefabContents(path);
                    try
                    {
                        if (RebuildAvatarAtOrigin(contents, "NetworkPlayer_" + id))
                        {
                            PrefabUtility.SaveAsPrefabAsset(contents, path);
                            log.AppendLine($"- NetworkPlayer_{id}: 새 아바타 적용");
                        }
                        else log.AppendLine($"- NetworkPlayer_{id}: 아바타를 만들지 못함");
                    }
                    finally { PrefabUtility.UnloadPrefabContents(contents); }
                }
                AssetDatabase.SaveAssets();
                // 다음 플레이 때 발 높이 측정값을 새로 기록 (자동 이동은 다시 하지 않음)
            }
            catch (System.Exception ex) { Debug.LogException(ex); log.AppendLine("오류: " + ex.Message); }
            System.IO.File.WriteAllText(AvatarFixMarker, log.ToString());
            AssetDatabase.ImportAsset(AvatarFixMarker);
            return log.ToString();
        }

        /// <summary>지금 붙은 Humanoid 아바타의 뼈 연결을 그대로 쓰고, 루트를 원점으로 둔 새 아바타를 만든다.</summary>
        private static bool RebuildAvatarAtOrigin(GameObject contents, string saveName)
        {
            Animator animator = contents.GetComponentInChildren<Animator>(true);
            if (animator == null || animator.avatar == null || !animator.avatar.isHuman) return false;
            Transform modelRoot = animator.transform;

            HumanDescription hd = animator.avatar.humanDescription;
            var skeleton = new List<SkeletonBone>();
            foreach (Transform x in modelRoot.GetComponentsInChildren<Transform>(true))
            {
                bool isRoot = x == modelRoot;
                skeleton.Add(new SkeletonBone
                {
                    name = x.name,
                    position = isRoot ? Vector3.zero : x.localPosition,
                    rotation = isRoot ? Quaternion.identity : x.localRotation,
                    scale = x.localScale,
                });
            }
            hd.skeleton = skeleton.ToArray();

            Vector3 oldPos = modelRoot.position;
            Quaternion oldRot = modelRoot.rotation;
            modelRoot.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            Avatar avatar;
            try { avatar = AvatarBuilder.BuildHumanAvatar(modelRoot.gameObject, hd); }
            finally { modelRoot.SetPositionAndRotation(oldPos, oldRot); }
            if (avatar == null || !avatar.isValid) return false;

            if (!AssetDatabase.IsValidFolder(BakedDir)) AssetDatabase.CreateFolder("Assets/LastTruck/Character", "Baked");
            avatar.name = saveName + "_Avatar";
            string avatarPath = $"{BakedDir}/{saveName}_Avatar.asset";
            AssetDatabase.DeleteAsset(avatarPath);
            AssetDatabase.CreateAsset(avatar, avatarPath);
            animator.avatar = avatar;
            return true;
        }


        private const string MeasureFeetPrefKey = "LastTruck.CharacterTripoModelTool.MeasureFeetNextPlay";
        private const string SingleAvatarFixMarker = "Assets/LastTruck/Character/Baked/avatar_fix_single_v1.txt";

        [MenuItem("LastTruck/Character/다음 플레이 때 발 높이 재기 (기록만)", priority = 207)]
        private static void MeasureFeetNextPlayMenu()
        {
            EditorPrefs.SetBool(MeasureFeetPrefKey, true);
            EditorUtility.DisplayDialog("발 높이 재기", "플레이를 누르면 캐릭터 20개의 발 높이를 재서\nAssets/LastTruck/Character/Baked/feet_play_check.txt 에 기록합니다.", "확인");
        }

        /// <summary>싱글 Character 프리팹 10개도 루트 위치가 아바타에 들어가 있어 떠 있었다 → 루트 원점 아바타로 다시 만든다.</summary>
        private static string FixFloatingSingleAvatars()
        {
            var log = new System.Text.StringBuilder();
            try
            {
                foreach (string id in FeetRefIds.Concat(FeetFixIds))
                {
                    string path = $"Assets/LastTruck/Character/Prefabs/{id}.prefab";
                    if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null) continue;
                    GameObject contents = PrefabUtility.LoadPrefabContents(path);
                    try
                    {
                        if (RebuildAvatarAtOrigin(contents, id + "_Single"))
                        {
                            PrefabUtility.SaveAsPrefabAsset(contents, path);
                            log.AppendLine($"- {id}: 새 아바타 적용");
                        }
                        else log.AppendLine($"- {id}: 아바타를 만들지 못함");
                    }
                    finally { PrefabUtility.UnloadPrefabContents(contents); }
                }
                AssetDatabase.SaveAssets();
            }
            catch (System.Exception ex) { Debug.LogException(ex); log.AppendLine("오류: " + ex.Message); }
            System.IO.File.WriteAllText(SingleAvatarFixMarker, log.ToString());
            AssetDatabase.ImportAsset(SingleAvatarFixMarker);
            return log.ToString();
        }

        // ───────────────────── 과학자 모델만 scientist_2로 교체 ─────────────────────
        private const string Scientist2Marker = "Assets/LastTruck/Character/Baked/scientist2_applied.txt";

        /// <summary>
        /// Scientist 싱글/네트워크 프리팹의 모델만 New Folder/scientist_2.fbx로 바꾼다.
        /// 능력·스탯·애니메이터(애니메이션)·충돌체 등은 프리팹에 그대로 남고, 보이는 모델(메쉬/뼈/아바타)만 바뀐다.
        /// 셰이더는 기존 Scientist_Character 머티리얼(같은 텍스처), 키는 예전 BlackSmith 기준값.
        /// </summary>
        private static string ApplyScientist2()
        {
            var log = new System.Text.StringBuilder();
            try
            {
                const string refFile = "Assets/LastTruck/Character/Baked/reference_blacksmith.txt";
                if (System.IO.File.Exists(refFile))
                    s_RefWorldHeight = float.Parse(System.IO.File.ReadAllText(refFile).Split('|')[0], System.Globalization.CultureInfo.InvariantCulture);

                Entry e = Make("scientist_2", "scientist_boy_3d_model_basecolor", "Scientist");
                log.AppendLine(Apply(e));
                MarkApplied(e);
                AssetDatabase.SaveAssets();
                RestoreAllPrefabs();   // 교체 직후 뼈 위치 보정 (머리만 보이는 문제 방지)

                // 다음 플레이 한 번: 과학자 초상화 다시 찍기 + 발 높이 기록
                EditorPrefs.SetBool(PosedPortraitPrefKey, true);
                EditorPrefs.SetBool(MeasureFeetPrefKey, true);
            }
            catch (System.Exception ex) { Debug.LogException(ex); log.AppendLine("오류: " + ex.Message); }
            finally { s_RefWorldHeight = null; }
            System.IO.File.WriteAllText(Scientist2Marker, log.ToString());
            AssetDatabase.ImportAsset(Scientist2Marker);
            return log.ToString();
        }
        private static Transform TopChildUnder(Transform parent, Transform t)
        {
            if (t == null || t == parent || !t.IsChildOf(parent)) return null;
            while (t.parent != null && t.parent != parent) t = t.parent;
            return t.parent == parent ? t : null;
        }
    }
}
