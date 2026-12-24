using UnityEngine;
using UnityEngine.AI;

/// <summary>
/// 돌진 이동과 충돌 판정. EnemyAI가 공격(Active) 단계 동안 매 프레임 Tick을 호출합니다.
/// NavMeshAgent는 벽을 피해 가므로 직접 앞으로 밀고, 벽은 따로 검사합니다.
/// </summary>
public class EnemyCharge
{
    public enum Result { Running, Finished, HitWall, HitVehicle }

    private const float UnitRadius = 0.5f;
    private const float JustDodgeLeadTime = 0.15f; // 닿기 직전 이 시간 안에 피하면 저스트 회피로 인정
    private const float WallCheckHalfWidth = 0.45f; // NavMesh가 벽에서 0.5m 떨어져 있어, 이보다 넓으면 벽 옆에서 시작부터 겹침
    private const float MinionPushTime = 0.2f;

    private static readonly Collider[] s_hits = new Collider[16];

    private readonly EnemyAI owner;
    private readonly NavMeshAgent agent;
    private readonly LayerMask wallLayers;
    private readonly int vehicleMask;
    private readonly Vector3 halfExtents;

    private EnemyAttackData attack;
    private Vector3 direction;
    private float remaining;
    private bool unitResolved; // 이번 돌진에서 플레이어를 이미 맞혔거나 저스트 회피로 처리했는지

    public float Width => halfExtents.x * 2f;

    public EnemyCharge(EnemyAI owner, NavMeshAgent agent, LayerMask wallLayers)
    {
        this.owner = owner;
        this.agent = agent;
        this.wallLayers = wallLayers;
        vehicleMask = LayerMask.GetMask("Vehicle");

        Vector3 size = owner.TryGetComponent(out BoxCollider box) ? box.size : Vector3.one;
        halfExtents = Vector3.Scale(size, owner.transform.lossyScale) * 0.5f;
    }

    /// <summary>
    /// 몸 앞면이 벽에 닿을 때까지 나아갈 수 있는 거리 (최대 maxDistance)
    /// </summary>
    public float DistanceToWall(Vector3 dir, float maxDistance)
    {
        const float halfDepth = 0.05f;
        var half = new Vector3(Mathf.Min(WallCheckHalfWidth, halfExtents.x), halfExtents.y * 0.5f, halfDepth);
        float front = halfExtents.z - halfDepth;
        if (Physics.BoxCast(owner.transform.position, half, dir, out RaycastHit hit, Quaternion.LookRotation(dir),
            maxDistance + front, wallLayers, QueryTriggerInteraction.Ignore))
        {
            return Mathf.Max(0f, hit.distance - front);
        }
        return maxDistance;
    }

    /// <summary>
    /// 대상까지 벽 없이 곧게 돌진할 수 있는지
    /// </summary>
    public bool IsPathClear(Transform target)
    {
        Vector3 delta = target.position - owner.transform.position;
        delta.y = 0f;
        float needed = delta.magnitude - halfExtents.z;
        return needed <= 0f || DistanceToWall(delta.normalized, needed) >= needed - 0.1f;
    }

    public void Begin(EnemyAttackData attackData, Vector3 dir)
    {
        attack = attackData;
        direction = dir;
        remaining = attackData.chargeDistance;
        unitResolved = false;
    }

    public Result Tick(float deltaTime)
    {
        float step = Mathf.Min(attack.chargeSpeed * deltaTime, remaining);
        if (step <= 0f) return remaining <= 0f ? Result.Finished : Result.Running;

        float wallDistance = DistanceToWall(direction, step);
        bool hitWall = wallDistance < step;

        Vector3 before = agent.nextPosition;
        agent.Move(direction * Mathf.Min(step, wallDistance));
        float moved = Vector3.Dot(agent.nextPosition - before, direction);
        remaining -= step;
        owner.transform.rotation = Quaternion.LookRotation(direction);

        PushMinionsAside();
        ResolveUnit(step);
        if (ResolveVehicle(step)) return Result.HitVehicle;
        if (hitWall) return Result.HitWall;
        // 벽이 아닌 것(토템, 맵 경계 등)에 막혀 더 나아가지 못함
        if (moved < step * 0.5f) return Result.Finished;
        return remaining <= 0f ? Result.Finished : Result.Running;
    }

    private void ResolveUnit(float step)
    {
        if (unitResolved) return;
        Unit unit = PlayerPawnManager.ActiveUnit;
        if (unit == null || !unit.gameObject.activeInHierarchy || unit.IsDead) return;

        GetLanePosition(unit.transform.position, out float forward, out float side);
        if (side > halfExtents.x + UnitRadius || forward < -halfExtents.z - UnitRadius) return;

        float gap = forward - halfExtents.z - UnitRadius;
        if (unit.IsJustDodgeWindowActive && gap <= attack.chargeSpeed * JustDodgeLeadTime)
        {
            // 옆으로 빠져나가 실제로는 닿지 않더라도 직전에 피했으면 인정
            unit.ActivateJustDodgeEffects();
            unitResolved = true;
        }
        else if (gap <= step)
        {
            unit.TakeDamage(attack.meleeDamage);
            unitResolved = true;
        }
    }

    private bool ResolveVehicle(float step)
    {
        Vector3 half = halfExtents + new Vector3(0f, 0f, 0.1f + step * 0.5f);
        int count = Physics.OverlapBoxNonAlloc(agent.nextPosition + Vector3.up * halfExtents.y, half, s_hits,
            Quaternion.LookRotation(direction), vehicleMask, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Vehicle vehicle = s_hits[i].GetComponentInParent<Vehicle>();
            if (vehicle == null || vehicle.IsDead) continue;
            vehicle.TakeDamage(attack.VehicleDamage);
            return true;
        }
        return false;
    }

    private void PushMinionsAside()
    {
        var enemies = EnemyAI.ActiveEnemies;
        for (int i = 0; i < enemies.Count; i++)
        {
            EnemyAI other = enemies[i];
            if (other == null || other == owner || other.IsDormant || other.IsBeingPushed) continue;

            GetLanePosition(other.transform.position, out float forward, out float side);
            float clearance = halfExtents.x + 0.8f;
            if (forward < 0f || forward > halfExtents.z + 2.5f || side >= clearance) continue;

            Vector3 right = Vector3.Cross(Vector3.up, direction);
            float sign = Vector3.Dot(other.transform.position - owner.transform.position, right) >= 0f ? 1f : -1f;
            other.ApplySmoothPush(right * (sign * (clearance - side + 0.2f)), MinionPushTime);
        }
    }

    /// <summary>
    /// 돌진 방향 기준 앞쪽 거리와 옆으로 벗어난 거리
    /// </summary>
    private void GetLanePosition(Vector3 position, out float forward, out float side)
    {
        Vector3 delta = position - owner.transform.position;
        delta.y = 0f;
        forward = Vector3.Dot(delta, direction);
        side = (delta - direction * forward).magnitude;
    }
}
