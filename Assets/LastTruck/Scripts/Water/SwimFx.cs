using UnityEngine;

namespace LastTruck
{
    /// <summary>
    /// 수영 물 연출 묶음 (Resources/Water/SwimFx.asset). Stylized Water 3의 물보라·물결 파티클을 가리킨다.
    /// 에셋은 Tools/Last Truck/Swim: Build Animations 메뉴가 만든다.
    /// </summary>
    [CreateAssetMenu(menuName = "Last Truck/Swim Fx")]
    public class SwimFx : ScriptableObject
    {
        [Tooltip("물에 뛰어들 때 한 번 터지는 물보라 (로컬 공간 파티클).")]
        public GameObject splash;
        [Tooltip("물속에서 움직일 때 뒤로 남는 물결 (월드 공간, 계속 나온다).")]
        public GameObject rippleTrail;
        [Tooltip("제자리 헤엄칠 때 몸 둘레에 퍼지는 동그란 물결.")]
        public GameObject rippleIdle;
        [Tooltip("물보라 크기 배율 (원본은 큰 바다용이라 캐릭터에 맞게 줄인다).")]
        public float splashScale = 0.45f;

        /// <summary>at(물 표면)에 물보라를 한 번 터뜨린다. strength 0~1 = 떨어진 속도.</summary>
        public void Splash(Vector3 at, float strength)
        {
            if (splash == null) return;
            GameObject go = Instantiate(splash, at, Quaternion.identity);
            go.transform.localScale = Vector3.one * splashScale * Mathf.Lerp(0.7f, 1.2f, strength);
            Destroy(go, 2.5f);
        }

        /// <summary>계속 나오는 물결 파티클을 owner 아래에 하나 만든다 (처음엔 꺼 둔다).</summary>
        public ParticleSystem Spawn(GameObject prefab, Transform owner, float sizeScale)
        {
            GameObject go = Instantiate(prefab, owner);
            go.transform.localPosition = Vector3.zero;   // 회전은 프리팹 그대로 (물결이 수면에 눕도록 돌려져 있다)
            ParticleSystem ps = go.GetComponent<ParticleSystem>();
            if (ps == null) { Destroy(go); return null; }
            foreach (ParticleSystem each in go.GetComponentsInChildren<ParticleSystem>(true))
            {
                ParticleSystem.MainModule main = each.main;
                main.startSizeMultiplier *= sizeScale;
            }
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            return ps;
        }
    }
}
