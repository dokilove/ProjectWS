using UnityEngine;

/// <summary>
/// 코트 자락 뼈(SD_Coat_F/S/B_L/R_01~02)를 이동에 따라 흩날리게 합니다.
/// - 애니메이션 자세를 기준으로 삼고, 그 위에 흔들림만 더함
/// - 다리가 자락 밖으로 나오려 하면 자락을 바깥으로 밀어내고, 이웃한 자락도 함께 따라가 천이 찢어져 보이지 않게 함
/// - 불릿 타임(timeScale 감소) 중에도 플레이어처럼 실제 시간 기준으로 움직임
/// 코트 뼈가 없는 모델에서는 아무 일도 하지 않습니다.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(-50)] // AfterimageTrail이 포즈를 굽기 전에 적용
public class CoatSway : MonoBehaviour
{
    [Tooltip("전체 흔들림 세기 (0이면 다리만 피하고 흔들리지 않음)")]
    [Range(0f, 2f)]
    [SerializeField] private float amount = 1f;

    [Tooltip("초당 흔들리는 횟수. 높을수록 빨리 제자리로 돌아옴")]
    [SerializeField] private float frequency = 1.7f;

    [Tooltip("흔들림이 잦아드는 정도 (1이면 한 번에 멈춤, 낮을수록 오래 흔들림)")]
    [Range(0.05f, 1f)]
    [SerializeField] private float damping = 0.35f;

    [Tooltip("출발하거나 멈출 때 뒤처지는 정도")]
    [Range(0f, 1f)]
    [SerializeField] private float inertia = 0.4f;

    [Tooltip("계속 달릴 때 뒤로 날리는 정도")]
    [SerializeField] private float windDrag = 1.5f;

    [Tooltip("달릴 때 자락이 펄럭이는 각도")]
    [SerializeField] private float flutterAngle = 8f;

    [Tooltip("마디마다 벌어질 수 있는 최대 각도 (위, 아래)")]
    [SerializeField] private Vector2 maxAngles = new Vector2(20f, 32f);

    private const int ChainCount = 6;
    private const int LevelCount = 2;
    private const float MaxDeltaTime = 0.1f;
    private const float TeleportDistance = 3f;      // 한 프레임에 이보다 멀리 움직이면 순간이동으로 보고 초기화
    private const float FullFlutterSpeed = 5f;
    private const float FlutterSpeed = 9f;          // 펄럭임의 빠르기 (라디안/초)
    private const float MaxInwardAngle = 3f;        // 자락이 다리 쪽으로 들어갈 수 있는 각도
    private const float MaxPushAngle = 55f;
    private const float PushSmoothTime = 0.03f;
    private const float FlapHalfWidth = 0.06f;      // 이 안에 있는 다리는 그대로, 벗어난 만큼은 약하게 밀어냄
    private const float FlapFalloff = 0.10f;

    // 앞 왼쪽에서 시작해 뒤를 돌아 앞 오른쪽까지 이웃한 순서. 앞은 트여 있으므로 처음과 끝은 이웃이 아님
    private static readonly string[] ChainNames = { "F_L", "S_L", "B_L", "B_R", "S_R", "F_R" };

    private class Bone
    {
        public Transform transform;
        public Vector3 tipLocal;
        public Vector3 outwardLocal;        // 골반 기준 바깥 방향
        public readonly SwaySpring spring = new SwaySpring();
        public Quaternion animatedRotation;
        public Quaternion writtenRotation;
        public float push;
        public float wantedPush;
        public Vector3 sway;
        public Vector3 axis;
        public Vector3 outward;
        public float length;
    }

    private struct LegPoint
    {
        public Transform from;
        public Transform to;
        public float t;
        public float radius;
    }

    private Bone[,] bones;
    private LegPoint[] legPoints;
    private Vector3[] legPositions;
    private Transform pelvis;
    private Vector3 lastPelvisPosition;
    private float flutterTime;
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
        bones = null;
        needsReset = true;

        Transform[] all = GetComponentsInChildren<Transform>(true);
        pelvis = Find(all, "Bip001 Pelvis");
        if (pelvis == null) return;

        var found = new Bone[ChainCount, LevelCount];
        for (int c = 0; c < ChainCount; c++)
        {
            Transform upper = Find(all, $"SD_Coat_{ChainNames[c]}_01");
            Transform lower = Find(all, $"SD_Coat_{ChainNames[c]}_02");
            if (upper == null || lower == null) return;

            // 코트 뼈는 골반의 자식이므로 골반 기준 위치에서 높이 축(x)을 빼면 바깥 방향이 됨
            Vector3 outward = upper.localPosition;
            outward.x = 0f;
            // 아래 마디에는 자식이 없으므로 위 마디와 같은 방향·길이로 끝점을 잡음
            found[c, 0] = CreateBone(upper, lower.localPosition, outward.normalized);
            found[c, 1] = CreateBone(lower, lower.localPosition, outward.normalized);
        }

        var points = new System.Collections.Generic.List<LegPoint>();
        foreach (string side in new[] { "L", "R" })
        {
            Transform thigh = Find(all, $"Bip001 {side} Thigh");
            Transform calf = Find(all, $"Bip001 {side} Calf");
            Transform foot = Find(all, $"Bip001 {side} Foot");
            if (thigh == null || calf == null || foot == null) return;
            points.Add(new LegPoint { from = thigh, to = calf, t = 0.4f, radius = 0.095f });
            points.Add(new LegPoint { from = thigh, to = calf, t = 0.7f, radius = 0.09f });
            points.Add(new LegPoint { from = thigh, to = calf, t = 1f, radius = 0.085f });
            points.Add(new LegPoint { from = calf, to = foot, t = 0.35f, radius = 0.08f });
            points.Add(new LegPoint { from = calf, to = foot, t = 0.7f, radius = 0.065f });
            points.Add(new LegPoint { from = calf, to = foot, t = 1f, radius = 0.06f });
        }
        legPoints = points.ToArray();
        legPositions = new Vector3[legPoints.Length];
        bones = found;
    }

    private static Bone CreateBone(Transform t, Vector3 tipLocal, Vector3 outwardLocal)
    {
        return new Bone
        {
            transform = t,
            tipLocal = tipLocal,
            outwardLocal = outwardLocal,
            animatedRotation = t.localRotation,
            writtenRotation = t.localRotation
        };
    }

    private static Transform Find(Transform[] all, string boneName)
    {
        foreach (Transform t in all)
        {
            if (t.name == boneName) return t;
        }
        return null;
    }

    /// <summary>
    /// 애니메이션이 적용된 현재 자세에서 deltaTime만큼 흔들림을 진행하고 뼈에 적용합니다.
    /// </summary>
    public void Simulate(float deltaTime)
    {
        if (bones == null) return;

        deltaTime = Mathf.Min(deltaTime, MaxDeltaTime);
        flutterTime += deltaTime * FlutterSpeed;

        foreach (Bone bone in bones)
        {
            // 애니메이터가 이번 프레임에 값을 쓰지 않았다면 지난번 흔들림이 남아 있으므로 원래 값을 되돌림
            if (bone.transform.localRotation == bone.writtenRotation) bone.transform.localRotation = bone.animatedRotation;
            else bone.animatedRotation = bone.transform.localRotation;
        }

        for (int i = 0; i < legPoints.Length; i++)
        {
            legPositions[i] = Vector3.Lerp(legPoints[i].from.position, legPoints[i].to.position, legPoints[i].t);
        }

        if ((pelvis.position - lastPelvisPosition).sqrMagnitude > TeleportDistance * TeleportDistance) needsReset = true;
        lastPelvisPosition = pelvis.position;

        // 아래 마디는 위 마디가 움직인 뒤의 자세를 기준으로 계산
        for (int level = 0; level < LevelCount; level++) UpdateLevel(level, deltaTime);
        needsReset = false;
    }

    private void UpdateLevel(int level, float deltaTime)
    {
        float maxAngle = maxAngles[level];

        for (int c = 0; c < ChainCount; c++)
        {
            Bone bone = bones[c, level];
            Vector3 head = bone.transform.position;
            Vector3 target = bone.transform.TransformPoint(bone.tipLocal);
            bone.length = Vector3.Distance(head, target);
            bone.axis = (target - head) / bone.length;
            bone.outward = Vector3.ProjectOnPlane(pelvis.TransformDirection(bone.outwardLocal), bone.axis).normalized;

            if (needsReset) bone.spring.Reset(target);
            bone.spring.Step(target, deltaTime, frequency, damping, inertia, windDrag, bone.length);

            Vector3 velocity = bone.spring.TargetVelocity;
            velocity.y = 0f;
            float speed = Mathf.Clamp01(velocity.magnitude / FullFlutterSpeed);
            float flutter = Mathf.Sin(flutterTime - level * 1.2f + c * 1.9f) * flutterAngle * (level + 1) * 0.5f * speed;

            Vector3 sway = Vector3.ProjectOnPlane(bone.spring.Offset, bone.axis) + bone.outward * (bone.length * flutter * Mathf.Deg2Rad);
            bone.sway = SwaySpring.SoftLimit(sway * amount, bone.length * Mathf.Tan(maxAngle * Mathf.Deg2Rad));
            bone.wantedPush = GetLegPush(bone, head, level);
        }

        float pushSmoothing = needsReset ? 1f : 1f - Mathf.Exp(-deltaTime / PushSmoothTime);
        for (int c = 0; c < ChainCount; c++)
        {
            Bone bone = bones[c, level];
            Bone previous = bones[Mathf.Max(0, c - 1), level];
            Bone next = bones[Mathf.Min(ChainCount - 1, c + 1), level];

            // 이웃한 자락이 따로 놀아 천이 늘어나지 않게 서로 끌어당김
            Vector3 sway = bone.sway * 0.5f + (previous.sway + next.sway) * 0.25f;
            float push = Mathf.Max(bone.wantedPush, 0.5f * Mathf.Max(previous.wantedPush, next.wantedPush));
            bone.push = Mathf.Lerp(bone.push, push, pushSmoothing);

            Apply(bone, sway);
        }
    }

    /// <summary>
    /// 다리가 자락 안쪽에 들어오도록 자락을 바깥으로 돌려야 하는 각도
    /// </summary>
    private float GetLegPush(Bone bone, Vector3 head, int level)
    {
        Vector3 side = Vector3.Cross(bone.axis, bone.outward);
        float reach = bone.length * (level == 0 ? 1.3f : 1.8f);
        float push = 0f;

        for (int i = 0; i < legPositions.Length; i++)
        {
            Vector3 relative = legPositions[i] - head;
            float along = Vector3.Dot(relative, bone.axis);
            if (along < 0.02f || along > reach) continue;

            float beside = Mathf.Abs(Vector3.Dot(relative, side)) - FlapHalfWidth;
            float weight = 1f - Mathf.Clamp01(beside / FlapFalloff);
            if (weight <= 0f) continue;

            float depth = Vector3.Dot(relative, bone.outward) + legPoints[i].radius;
            if (depth <= 0f) continue;

            push = Mathf.Max(push, Mathf.Atan2(depth, Mathf.Max(along, bone.length * 0.6f)) * Mathf.Rad2Deg * weight);
        }
        return Mathf.Min(push, MaxPushAngle);
    }

    private static void Apply(Bone bone, Vector3 sway)
    {
        Vector3 direction = (bone.axis * bone.length + sway).normalized;

        // 바깥으로 벌어진 각도가 다리를 피하는 데 필요한 각도보다 작으면 그만큼 더 벌림
        float angle = Mathf.Atan2(Vector3.Dot(direction, bone.outward), Vector3.Dot(direction, bone.axis)) * Mathf.Rad2Deg;
        float minimum = bone.push > 0.01f ? bone.push : -MaxInwardAngle;
        if (angle < minimum)
        {
            direction = Quaternion.AngleAxis(minimum - angle, Vector3.Cross(bone.axis, bone.outward)) * direction;
            bone.spring.CancelVelocityInto(bone.outward);
        }

        bone.transform.rotation = Quaternion.FromToRotation(bone.axis, direction) * bone.transform.rotation;
        bone.writtenRotation = bone.transform.localRotation;
    }
}
