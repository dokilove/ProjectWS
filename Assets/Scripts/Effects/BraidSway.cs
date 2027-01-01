using UnityEngine;

/// <summary>
/// 땋은 머리 뼈(SD_Braid_L/R_01~03)를 이동과 동작에 따라 찰랑거리게 합니다.
/// - 애니메이션이 정한 자세(팔을 피하는 움직임)를 기준으로 삼고, 그 위에 흔들림만 더함
/// - 팔·몸통에는 애니메이션 자세보다 더 깊이 들어가지 않게 밀어냄
/// - 불릿 타임(timeScale 감소) 중에도 플레이어처럼 실제 시간 기준으로 움직임
/// 땋은 머리 뼈가 없는 모델에서는 아무 일도 하지 않습니다.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-50)] // AfterimageTrail이 포즈를 굽기 전에 적용
public class BraidSway : MonoBehaviour
{
    [Tooltip("전체 흔들림 세기 (0이면 애니메이션 그대로)")]
    [Range(0f, 2f)]
    [SerializeField] private float amount = 1f;

    [Tooltip("초당 흔들리는 횟수. 높을수록 빨리 제자리로 돌아옴")]
    [SerializeField] private float frequency = 2f;

    [Tooltip("흔들림이 잦아드는 정도 (1이면 한 번에 멈춤, 낮을수록 오래 찰랑거림)")]
    [Range(0.05f, 1f)]
    [SerializeField] private float damping = 0.3f;

    [Tooltip("출발하거나 멈출 때 뒤처지는 정도")]
    [Range(0f, 1f)]
    [SerializeField] private float inertia = 0.3f;

    [Tooltip("계속 달릴 때 뒤로 날리는 정도")]
    [SerializeField] private float windDrag = 0.6f;

    [Tooltip("뼈마다 벌어질 수 있는 최대 각도 (뿌리, 중간, 끝)")]
    [SerializeField] private Vector3 maxAngles = new Vector3(8f, 16f, 24f);

    private const int BoneCount = 3;
    private const float MaxDeltaTime = 0.1f;
    private const float TeleportDistance = 3f;    // 한 프레임에 이보다 멀리 움직이면 순간이동으로 보고 초기화
    private static readonly float[] BraidRadii = { 0.036f, 0.039f, 0.033f };

    private class Bone
    {
        public Transform transform;
        public Vector3 tipLocal;
        public float length;
        public int index;               // 0 뿌리, 1 중간, 2 끝
        public float radius;
        public readonly SwaySpring spring = new SwaySpring();
        public Vector3 lastTip;
        public Quaternion animatedRotation;
        public Quaternion writtenRotation;
        public Vector3 animatedHead;
        public Vector3 animatedTip;
    }

    private struct Capsule
    {
        public Transform start;
        public Transform end;       // null이면 previous -> start 방향으로 length만큼 뻗음 (손)
        public Transform previous;
        public float length;
        public float radius;
    }

    private Bone[][] chains;
    private Capsule[] capsules;
    private bool needsReset = true;

    private void Awake()
    {
        Initialize();
    }

    private void OnEnable()
    {
        // 차량에서 내릴 때처럼 다시 켜지면 이전 위치의 흔들림이 이어지지 않게 함
        needsReset = true;
    }

    private void LateUpdate()
    {
        // 불릿 타임 중 플레이어 애니메이션은 실제 속도로 재생되므로 흔들림도 실제 시간을 사용. 일시정지 중에는 멈춤
        Simulate(Time.timeScale > 0.01f ? Time.unscaledDeltaTime : 0f);
    }

    /// <summary>
    /// 뼈를 이름으로 찾아 연결합니다. (모델이 바뀌면 다시 호출)
    /// </summary>
    public void Initialize()
    {
        Transform[] all = GetComponentsInChildren<Transform>(true);
        Bone[] left = BuildChain(all, "SD_Braid_L_0");
        Bone[] right = BuildChain(all, "SD_Braid_R_0");
        needsReset = true;

        if (left == null || right == null)
        {
            chains = null;
            return;
        }

        chains = new[] { left, right };

        var list = new System.Collections.Generic.List<Capsule>();
        foreach (string side in new[] { "L", "R" })
        {
            Transform upper = Find(all, $"Bip001 {side} UpperArm");
            Transform fore = Find(all, $"Bip001 {side} Forearm");
            Transform hand = Find(all, $"Bip001 {side} Hand");
            if (upper == null || fore == null || hand == null) continue;
            list.Add(new Capsule { start = upper, end = fore, radius = 0.064f });
            list.Add(new Capsule { start = fore, end = hand, radius = 0.064f });
            list.Add(new Capsule { start = hand, previous = fore, length = 0.072f, radius = 0.036f });
        }
        Transform spine = Find(all, "Bip001 Spine");
        Transform neck = Find(all, "Bip001 Neck");
        if (spine != null && neck != null) list.Add(new Capsule { start = spine, end = neck, radius = 0.14f });
        capsules = list.ToArray();
    }

    private static Transform Find(Transform[] all, string boneName)
    {
        foreach (Transform t in all)
        {
            if (t.name == boneName) return t;
        }
        return null;
    }

    private static Bone[] BuildChain(Transform[] all, string prefix)
    {
        var chain = new Bone[BoneCount];
        for (int i = 0; i < BoneCount; i++)
        {
            Transform t = Find(all, prefix + (i + 1));
            if (t == null) return null;
            chain[i] = new Bone { index = i, transform = t, radius = BraidRadii[i], writtenRotation = t.localRotation, animatedRotation = t.localRotation };
        }
        for (int i = 0; i < BoneCount; i++)
        {
            // 마지막 뼈에는 자식이 없으므로 바로 앞 뼈와 같은 방향·길이로 끝점을 잡음
            chain[i].tipLocal = chain[Mathf.Min(i + 1, BoneCount - 1)].transform.localPosition;
        }
        return chain;
    }

    /// <summary>
    /// 애니메이션이 적용된 현재 자세에서 deltaTime만큼 흔들림을 진행하고 뼈에 적용합니다.
    /// </summary>
    public void Simulate(float deltaTime)
    {
        if (chains == null) return;

        deltaTime = Mathf.Min(deltaTime, MaxDeltaTime);

        foreach (Bone[] chain in chains)
        {
            ReadAnimatedPose(chain);

            if (needsReset || (chain[0].animatedTip - chain[0].lastTip).sqrMagnitude > TeleportDistance * TeleportDistance)
            {
                ResetChain(chain);
            }

            foreach (Bone bone in chain) UpdateBone(bone, deltaTime);
        }
        needsReset = false;
    }

    private void ReadAnimatedPose(Bone[] chain)
    {
        foreach (Bone bone in chain)
        {
            // 애니메이터가 이번 프레임에 값을 쓰지 않았다면 지난번 흔들림이 남아 있으므로 원래 값을 되돌림
            if (bone.transform.localRotation == bone.writtenRotation) bone.transform.localRotation = bone.animatedRotation;
            else bone.animatedRotation = bone.transform.localRotation;
        }
        foreach (Bone bone in chain)
        {
            bone.animatedHead = bone.transform.position;
            bone.animatedTip = bone.transform.TransformPoint(bone.tipLocal);
            bone.length = Vector3.Distance(bone.animatedHead, bone.animatedTip);
        }
    }

    private void ResetChain(Bone[] chain)
    {
        foreach (Bone bone in chain)
        {
            bone.spring.Reset(bone.animatedTip);
        }
    }

    private void UpdateBone(Bone bone, float deltaTime)
    {
        // 부모 뼈는 이미 흔들린 상태이므로 머리 위치가 기준 자세와 다를 수 있음
        Vector3 head = bone.transform.position;
        Quaternion baseRotation = bone.transform.rotation;
        Vector3 target = bone.transform.TransformPoint(bone.tipLocal);

        bone.spring.Step(target, deltaTime, frequency, damping, inertia, windDrag, bone.length);
        bone.lastTip = bone.animatedTip;

        Vector3 axis = (target - head) / bone.length;
        float maxOffset = Mathf.Max(1e-4f, bone.length * Mathf.Tan(maxAngles[bone.index] * Mathf.Deg2Rad));

        Vector3 sway = SwaySpring.SoftLimit(Vector3.ProjectOnPlane(bone.spring.Offset * amount, axis), maxOffset);
        Vector3 tip = head + (target + sway - head).normalized * bone.length;
        tip = ResolveCollisions(bone, head, tip);

        bone.transform.rotation = Quaternion.FromToRotation(axis, (tip - head) / bone.length) * baseRotation;
        bone.writtenRotation = bone.transform.localRotation;
    }

    private Vector3 ResolveCollisions(Bone bone, Vector3 head, Vector3 tip)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (Capsule capsule in capsules)
            {
                Vector3 a = capsule.start.position;
                Vector3 b = capsule.end != null
                    ? capsule.end.position
                    : a + (a - capsule.previous.position).normalized * capsule.length;

                // 끝점과 가운데를 검사. 가운데를 밀어내려면 끝점은 두 배로 움직여야 함
                for (int k = 2; k >= 1; k--)
                {
                    float t = k * 0.5f;
                    float allowed = Mathf.Min(0f, Clearance(Vector3.Lerp(bone.animatedHead, bone.animatedTip, t), a, b, capsule.radius + bone.radius, out _));
                    float clearance = Clearance(Vector3.Lerp(head, tip, t), a, b, capsule.radius + bone.radius, out Vector3 normal);
                    if (clearance >= allowed) continue;

                    tip = head + (tip + normal * ((allowed - clearance) / t) - head).normalized * bone.length;
                    bone.spring.CancelVelocityInto(normal);
                }
            }
        }
        return tip;
    }

    private static float Clearance(Vector3 point, Vector3 a, Vector3 b, float radius, out Vector3 normal)
    {
        Vector3 ab = b - a;
        float t = Mathf.Clamp01(Vector3.Dot(point - a, ab) / Mathf.Max(1e-8f, ab.sqrMagnitude));
        Vector3 toPoint = point - (a + ab * t);
        float distance = toPoint.magnitude;
        normal = distance > 1e-5f ? toPoint / distance : Vector3.up;
        return distance - radius;
    }
}
