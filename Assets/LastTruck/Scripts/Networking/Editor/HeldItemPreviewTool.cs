using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace LastTruck.Networking.EditorTools
{
    /// <summary>
    /// 메뉴 "LastTruck > Character > 손에 든 아이템 미리보기".
    /// 지금 열린 씬의 먼 곳(1000, 0, 1000)에 캐릭터를 아이템 수만큼 한 줄로 세우고, 각자 아이템 하나씩을
    /// 게임과 같은 방법(WeaponController.heldMelee: 오른손 handslot.r / 총은 캐릭터 정면 기준)으로 쥐여 준다.
    /// 들고 있는 방향이 어색한 아이템을 한눈에 찾는 용도. "미리보기 지우기"로 지운다 (씬을 저장하지 않으면 남지 않는다).
    /// </summary>
    public static class HeldItemPreviewTool
    {
        private const string RootName = "[HeldItemPreview]";
        private const string CharacterPath = "Assets/LastTruck/Multiplayer/Prefabs/Characters/NetworkPlayer_Explorer.prefab";
        private static readonly Vector3 Origin = new Vector3(1000f, 0f, 1000f);
        private const float Spacing = 1.4f;

        [MenuItem("LastTruck/Character/손에 든 아이템 미리보기", priority = 220)]
        private static void Build()
        {
            Clear();
            var character = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPath);
            if (character == null) { Debug.LogWarning("[HeldItemPreview] 캐릭터 프리팹이 없습니다: " + CharacterPath); return; }

            var weapon = character.GetComponentInChildren<Combat.WeaponController>(true);
            if (weapon == null) { Debug.LogWarning("[HeldItemPreview] WeaponController가 없습니다."); return; }

            var so = new SerializedObject(weapon);
            SerializedProperty list = so.FindProperty("heldMelee");
            SerializedProperty rifle = so.FindProperty("rifleHeldPrefab");

            var root = new GameObject(RootName);
            root.transform.position = Origin;
            var names = new List<string>();

            int count = list != null ? list.arraySize : 0;
            int index = 0;
            for (int i = 0; i < count; i++)
            {
                SerializedProperty m = list.GetArrayElementAtIndex(i);
                var prefab = m.FindPropertyRelative("prefab").objectReferenceValue as GameObject;
                if (prefab == null) continue;
                string id = m.FindPropertyRelative("itemId").stringValue;
                Vector3 pos = m.FindPropertyRelative("localPosition").vector3Value;
                Vector3 euler = m.FindPropertyRelative("localEuler").vector3Value;
                float scale = m.FindPropertyRelative("scale").floatValue;
                bool gun = m.FindPropertyRelative("isGun").boolValue;
                bool plusZ = m.FindPropertyRelative("facesPlusZ").boolValue;

                GameObject c = SpawnPosed(character, root.transform, index, id);
                Transform slot = FindRightHandSlot(c);
                if (slot == null) { Object.DestroyImmediate(c); continue; }

                if (gun)
                {
                    var holder = new GameObject("HeldGun_" + id).transform;
                    holder.SetParent(slot, false);
                    holder.localPosition = pos;
                    holder.rotation = c.transform.rotation * Quaternion.Euler(euler);
                    GameObject visual = Object.Instantiate(prefab, holder);
                    visual.transform.localRotation = plusZ ? Quaternion.identity : Quaternion.Euler(0f, 180f, 0f);
                    visual.transform.localPosition = Vector3.zero;
                    visual.transform.localScale = Vector3.one * Mathf.Max(0.01f, scale);
                }
                else
                {
                    GameObject held = Object.Instantiate(prefab, slot);
                    held.transform.localPosition = pos;
                    held.transform.localRotation = Quaternion.Euler(euler);
                    held.transform.localScale = Vector3.one * Mathf.Max(0.01f, scale);
                }
                names.Add($"{index}: {id}");
                index++;
            }

            // 저격총 (따로 들고 다니는 모델: 캐릭터 기준으로 붙는다, 위치는 대략 오른손)
            var rifleObj = rifle != null ? rifle.objectReferenceValue as GameObject : null;
            if (rifleObj != null)
            {
                GameObject c = SpawnPosed(character, root.transform, index, "platinum_sniper_rifle");
                Transform hand = FindRightHandSlot(c);
                GameObject r = Object.Instantiate(rifleObj, c.transform);
                if (hand != null) r.transform.position = hand.position;
                r.transform.rotation = c.transform.rotation;
                names.Add($"{index}: platinum_sniper_rifle");
                index++;
            }

            Debug.Log("[HeldItemPreview] 왼쪽부터 (캐릭터는 +Z를 본다):\n" + string.Join("\n", names));
            RenderGrid(root.transform, names);

            SceneView view = SceneView.lastActiveSceneView;
            if (view != null)
            {
                Vector3 center = Origin + new Vector3((index - 1) * Spacing * 0.5f, 1f, 0f);
                view.LookAt(center, Quaternion.LookRotation(Vector3.back), index * Spacing * 0.55f);
            }
            Selection.activeGameObject = root;
        }

        [MenuItem("LastTruck/Character/손에 든 아이템 미리보기 - 옆에서 보기", priority = 221)]
        private static void SideView()
        {
            GameObject root = GameObject.Find(RootName);
            SceneView view = SceneView.lastActiveSceneView;
            if (root == null || view == null) return;
            view.LookAt(Origin + new Vector3(0f, 1f, 0f), Quaternion.LookRotation(Vector3.left), 3f);
        }

        /// <summary>캐릭터마다 앞(비스듬히)/옆 사진을 찍어 한 장으로 모아 Temp/HeldPreview에 저장한다.</summary>
        private static void RenderGrid(Transform root, List<string> names)
        {
            const int cell = 420;
            int n = root.childCount;
            if (n == 0) return;
            int cols = 5;
            int rows = Mathf.CeilToInt(n / (float)cols);
            var camGo = new GameObject("HeldPreviewCam");
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.55f, 0.6f, 0.65f);
            cam.fieldOfView = 30f;
            cam.nearClipPlane = 0.05f;
            var lightGo = new GameObject("HeldPreviewLight");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.2f;
            lightGo.transform.rotation = Quaternion.Euler(40f, 200f, 0f);

            var rt = new RenderTexture(cell, cell, 24);
            cam.targetTexture = rt;
            string dir = System.IO.Path.Combine(System.IO.Directory.GetCurrentDirectory(), "Temp", "HeldPreview");
            System.IO.Directory.CreateDirectory(dir);

            foreach (string view in new[] { "front", "side" })
            {
                var grid = new Texture2D(cols * cell, rows * cell, TextureFormat.RGB24, false);
                for (int i = 0; i < n; i++)
                {
                    Transform c = root.GetChild(i);
                    Bounds bb = new Bounds(c.position + Vector3.up, Vector3.one);
                    bool first = true;
                    foreach (Renderer r in c.GetComponentsInChildren<Renderer>())
                    {
                        if (first) { bb = r.bounds; first = false; } else bb.Encapsulate(r.bounds);
                    }
                    // 오른손 쪽을 가깝게 (몸 높이의 절반 정도가 보이게)
                    Transform hand = FindRightHandSlot(c.gameObject);
                    Vector3 target = hand != null ? Vector3.Lerp(hand.position, bb.center, 0.3f) : bb.center;
                    float dist = Mathf.Max(0.8f, bb.size.y * 1.5f);
                    Vector3 dirToCam = view == "front"
                        ? Quaternion.Euler(0f, 35f, 0f) * Vector3.forward   // 앞 오른쪽에서 (오른손이 보이게)
                        : Vector3.right;                                     // 캐릭터 오른쪽 옆 (+Z를 보면 오른쪽 = +X)
                    cam.transform.position = target + dirToCam * dist;
                    cam.transform.LookAt(target);
                    // 옆 캐릭터가 가리지 않게 이 캐릭터만 켠다
                    for (int k = 0; k < n; k++) root.GetChild(k).gameObject.SetActive(k == i);
                    cam.Render();
                    RenderTexture.active = rt;
                    var tex = new Texture2D(cell, cell, TextureFormat.RGB24, false);
                    tex.ReadPixels(new Rect(0, 0, cell, cell), 0, 0);
                    tex.Apply();
                    RenderTexture.active = null;
                    int cx = i % cols, cy = rows - 1 - i / cols;
                    grid.SetPixels(cx * cell, cy * cell, cell, cell, tex.GetPixels());
                    Object.DestroyImmediate(tex);
                }
                grid.Apply();
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, $"grid_{view}.png"), grid.EncodeToPNG());
                Object.DestroyImmediate(grid);
            }
            for (int k = 0; k < n; k++) root.GetChild(k).gameObject.SetActive(true);
            System.IO.File.WriteAllLines(System.IO.Path.Combine(dir, "order.txt"), names);
            cam.targetTexture = null;
            Object.DestroyImmediate(rt);
            Object.DestroyImmediate(camGo);
            Object.DestroyImmediate(lightGo);
            Debug.Log("[HeldItemPreview] 사진 저장: " + dir);
        }

        [MenuItem("LastTruck/Character/손에 든 아이템 미리보기 지우기", priority = 222)]
        private static void Clear()
        {
            GameObject old;
            while ((old = GameObject.Find(RootName)) != null) Object.DestroyImmediate(old);
        }

        /// <summary>캐릭터 하나를 놓고 기본 상태(가만히 서 있기)의 첫 자세로 만든다. 게임 스크립트는 끈다.</summary>
        private static GameObject SpawnPosed(GameObject prefab, Transform parent, int index, string label)
        {
            GameObject c = Object.Instantiate(prefab);
            c.name = $"{index}_{label}";
            foreach (MonoBehaviour b in c.GetComponentsInChildren<MonoBehaviour>(true)) b.enabled = false;
            c.transform.SetParent(parent, false);
            c.transform.localPosition = new Vector3(index * Spacing, 0f, 0f);
            c.transform.localRotation = Quaternion.identity;

            Animator anim = c.GetComponentInChildren<Animator>(true);
            if (anim != null && anim.runtimeAnimatorController != null)
            {
                AnimationClip idle = null;
                foreach (AnimationClip clip in anim.runtimeAnimatorController.animationClips)
                {
                    if (clip == null) continue;
                    if (idle == null) idle = clip;
                    if (clip.name.ToLowerInvariant().Contains("idle")) { idle = clip; break; }
                }
                if (idle != null)
                {
                    // 이 캐릭터에만 클립을 한 번 적용한다 (그래프를 지워도 뼈 자세는 남는다)
                    PlayableGraph graph = PlayableGraph.Create("HeldPreview");
                    var output = AnimationPlayableOutput.Create(graph, "pose", anim);
                    var play = AnimationClipPlayable.Create(graph, idle);
                    play.SetTime(0.3f);
                    output.SetSourcePlayable(play);
                    graph.Evaluate();
                    graph.Destroy();
                }
            }
            return c;
        }

        private static Transform FindRightHandSlot(GameObject c)
        {
            Animator anim = c.GetComponentInChildren<Animator>(true);
            if (anim == null || !anim.isHuman) return null;
            Transform hand = anim.GetBoneTransform(HumanBodyBones.RightHand);
            if (hand == null) return null;
            Transform slot = hand.Find("handslot.r");
            return slot != null ? slot : hand;
        }
    }
}
