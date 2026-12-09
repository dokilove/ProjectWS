using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 함께 움직이는 적 분대 (예: 소형 적 3마리).
/// 첫 번째 멤버가 리더로 배회하고 나머지는 대형을 유지하며 따라다닙니다.
/// 한 명이 감지/피격되면 분대 전체가 교전에 들어가며, 리더가 죽으면 다음 멤버가 리더가 됩니다.
/// </summary>
public class EnemySquad
{
    private readonly List<EnemyAI> members = new List<EnemyAI>(3);

    public IReadOnlyList<EnemyAI> Members => members;

    public int Count => members.Count;

    /// <summary>
    /// 현재 리더 (남은 멤버 중 첫 번째). 멤버가 없으면 null
    /// </summary>
    public EnemyAI Leader
    {
        get
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i] != null) return members[i];
            }
            return null;
        }
    }

    public void Add(EnemyAI member)
    {
        if (member != null && !members.Contains(member)) members.Add(member);
    }

    public void Remove(EnemyAI member)
    {
        members.Remove(member);
    }

    public int IndexOf(EnemyAI member) => members.IndexOf(member);

    /// <summary>
    /// 리더 기준 로컬 대형 오프셋. 0번 분대원은 왼쪽 뒤, 1번은 오른쪽 뒤, 이후는 한 줄씩 뒤로.
    /// </summary>
    public static Vector3 GetFormationOffset(int followerIndex, float spacing)
    {
        if (followerIndex < 0) return Vector3.zero;
        int row = followerIndex / 2 + 1;
        float side = (followerIndex % 2 == 0) ? -1f : 1f;
        return new Vector3(side * spacing, 0f, -row * spacing);
    }
}
