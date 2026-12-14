using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
#if UNITY_EDITOR
using UnityEditor;
#endif

public class DogWander : MonoBehaviour
{
    [Header("이동 설정")]
    [Tooltip("강아지가 걷는 속도 (m/s)")]
    public float moveSpeed = 0.8f;

    [Tooltip("방향 전환 회전 속도 (도/초)")]
    public float turnSpeed = 120f;

    [Tooltip("시작 위치 기준 자유롭게 돌아다닐 반경 (m)")]
    public float wanderRadius = 3.5f;

    [Tooltip("새로운 방향으로 바꾸는 시간 간격 (초)")]
    public Vector2 changeDirectionInterval = new Vector2(2.5f, 5.0f);

    [Tooltip("모델 정면 방향 보정 각도 (옆이나 뒤로 걸으면 90, -90, 180으로 변경)")]
    public float modelForwardAngleOffset = 0f;

    [Header("애니메이션 설정")]
    [Tooltip("비워두면 Golden Retriever Model.fbx 내의 애니메이션을 자동으로 찾아 재생합니다.")]
    public AnimationClip walkClip;

    [Tooltip("애니메이션 재생 속도 배율")]
    public float animationSpeed = 1.0f;

    private Vector3 m_HomePosition;
    private float m_FloorY;
    private Vector3 m_TargetDirection;
    private float m_DirectionTimer;

    private Animator m_Animator;
    private PlayableGraph m_PlayableGraph;
    private AnimationClipPlayable m_ClipPlayable;
    private float m_ClipLength;

    // 씬이 실행될 때 Golden Retriever 오브젝트에 스크립트가 안 붙어 있어도 자동으로 찾아 붙여줍니다.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void AutoAttachToDogInScene()
    {
        if (FindFirstObjectByType<DogWander>() != null || FindFirstObjectByType<DogStateMachine>() != null)
            return;

        Animator[] animators = FindObjectsByType<Animator>(FindObjectsSortMode.None);
        foreach (Animator anim in animators)
        {
            string objName = anim.gameObject.name.ToLowerInvariant();
            string avatarName = anim.avatar != null ? anim.avatar.name.ToLowerInvariant() : "";
            if (objName.Contains("golden") || objName.Contains("retriever") || objName.Contains("dog") ||
                avatarName.Contains("golden") || avatarName.Contains("retriever"))
            {
                anim.gameObject.AddComponent<DogWander>();
                Debug.Log($"[DogWander] '{anim.gameObject.name}' 오브젝트에 자유 보행 스크립트를 자동 연결했습니다.");
                return;
            }
        }
    }

    private void Start()
    {
        m_HomePosition = transform.position;
        m_FloorY = DetectFloorY(transform.position, transform.position.y);

        Vector3 pos = transform.position;
        pos.y = m_FloorY;
        transform.position = pos;

        m_TargetDirection = GetMoveForward();
        if (m_TargetDirection.sqrMagnitude < 0.01f)
            m_TargetDirection = Vector3.forward;

        PickNewDirection(false);
        SetupWalkingAnimation();
    }

    private void SetupWalkingAnimation()
    {
        m_Animator = GetComponentInChildren<Animator>();
        if (m_Animator == null)
            m_Animator = gameObject.AddComponent<Animator>();

        m_Animator.applyRootMotion = false;
        m_Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

#if UNITY_EDITOR
        if (walkClip == null)
        {
            string[] candidatePaths =
            {
                "Assets/Golden Retriever Model-d4ce1c735f9277cc1426b0453b86b617.fbx",
                "Assets/modeling/Golden Retriever Model.fbx"
            };
            foreach (string path in candidatePaths)
            {
                Object[] assets = AssetDatabase.LoadAllAssetsAtPath(path);
                foreach (Object asset in assets)
                {
                    if (asset is AnimationClip clip && !clip.name.StartsWith("__preview__"))
                    {
                        walkClip = clip;
                        break;
                    }
                }
                if (walkClip != null) break;
            }
        }
#endif

        // Animator Controller가 비어 있거나 walkClip이 있으면 PlayableGraph로 무한 반복 재생
        if (walkClip != null && m_Animator.runtimeAnimatorController == null)
        {
            walkClip.wrapMode = WrapMode.Loop;
            m_PlayableGraph = PlayableGraph.Create("DogWalkGraph");
            m_PlayableGraph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);

            var playableOutput = AnimationPlayableOutput.Create(m_PlayableGraph, "Animation", m_Animator);
            m_ClipPlayable = AnimationClipPlayable.Create(m_PlayableGraph, walkClip);
            m_ClipPlayable.SetSpeed(animationSpeed);
            m_ClipLength = walkClip.length;

            playableOutput.SetSourcePlayable(m_ClipPlayable);
            m_PlayableGraph.Play();
        }
        else if (m_Animator.runtimeAnimatorController != null)
        {
            m_Animator.speed = animationSpeed;
        }
    }

    private void Update()
    {
        // PlayableGraph 애니메이션 무한 루프 유지
        if (m_PlayableGraph.IsValid() && m_ClipPlayable.IsValid() && m_ClipLength > 0.01f)
        {
            m_ClipPlayable.SetSpeed(animationSpeed);
            if (m_ClipPlayable.GetTime() >= m_ClipLength)
            {
                m_ClipPlayable.SetTime(0);
            }
        }

        // 일정 시간마다 새로운 방향 선택
        m_DirectionTimer -= Time.deltaTime;
        if (m_DirectionTimer <= 0f)
        {
            PickNewDirection(false);
        }

        Vector3 currentMoveDir = GetMoveForward();
        Vector3 nextPos = transform.position + currentMoveDir * (moveSpeed * Time.deltaTime);

        // 1. 이동 반경을 벗어났거나, 2. 앞에 장애물이 있거나, 3. 앞쪽 바닥이 낭떠러지이면 방향 전환
        Vector2 flatOffsetFromHome = new Vector2(nextPos.x - m_HomePosition.x, nextPos.z - m_HomePosition.z);
        bool outOfRadius = flatOffsetFromHome.magnitude > wanderRadius;
        bool obstacleAhead = IsObstacleAhead(currentMoveDir);
        bool floorAhead = HasFloorAhead(nextPos, out float detectedFloorY);

        if (outOfRadius || obstacleAhead || !floorAhead)
        {
            PickNewDirection(true);
        }
        else
        {
            m_FloorY = Mathf.Lerp(m_FloorY, detectedFloorY, Time.deltaTime * 10f);
            nextPos.y = m_FloorY;
            transform.position = nextPos;
        }

        // 목표 방향으로 부드럽게 회전
        if (m_TargetDirection.sqrMagnitude > 0.001f)
        {
            Quaternion targetMoveRot = Quaternion.LookRotation(m_TargetDirection, Vector3.up);
            Quaternion targetModelRot = targetMoveRot * Quaternion.Euler(0f, -modelForwardAngleOffset, 0f);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, targetModelRot, turnSpeed * Time.deltaTime);
        }
    }

    private Vector3 GetMoveForward()
    {
        Vector3 dir = Quaternion.Euler(0f, modelForwardAngleOffset, 0f) * transform.forward;
        dir.y = 0f;
        return dir.sqrMagnitude > 0.001f ? dir.normalized : Vector3.forward;
    }

    private void PickNewDirection(bool turnTowardHome)
    {
        m_DirectionTimer = Random.Range(changeDirectionInterval.x, changeDirectionInterval.y);

        if (turnTowardHome)
        {
            Vector3 toHome = m_HomePosition - transform.position;
            toHome.y = 0f;
            if (toHome.sqrMagnitude > 0.1f)
            {
                float randomAngle = Random.Range(-55f, 55f);
                m_TargetDirection = (Quaternion.Euler(0f, randomAngle, 0f) * toHome.normalized).normalized;
                return;
            }
        }

        float angle = Random.Range(0f, 360f);
        m_TargetDirection = new Vector3(Mathf.Sin(angle * Mathf.Deg2Rad), 0f, Mathf.Cos(angle * Mathf.Deg2Rad)).normalized;
    }

    private bool IsObstacleAhead(Vector3 moveDir)
    {
        Vector3 rayOrigin = transform.position + Vector3.up * 0.25f;
        if (Physics.SphereCast(rayOrigin, 0.15f, moveDir, out RaycastHit hit, 0.55f, ~0, QueryTriggerInteraction.Ignore))
        {
            // 자기 자신의 콜라이더는 무시
            if (!hit.transform.IsChildOf(transform))
                return true;
        }
        return false;
    }

    private bool HasFloorAhead(Vector3 checkPos, out float floorY)
    {
        Vector3 rayOrigin = new Vector3(checkPos.x, transform.position.y + 0.6f, checkPos.z);
        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, 1.2f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!hit.transform.IsChildOf(transform))
            {
                floorY = hit.point.y;
                return true;
            }
        }
        floorY = m_FloorY;
        return true; // 바닥 콜라이더가 없는 곳에서도 멈추지 않고 기존 높이로 걷도록 허용
    }

    private float DetectFloorY(Vector3 pos, float fallbackY)
    {
        Vector3 rayOrigin = pos + Vector3.up * 0.6f;
        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, 2.0f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!hit.transform.IsChildOf(transform))
                return hit.point.y;
        }
        return fallbackY;
    }

    private void OnDestroy()
    {
        if (m_PlayableGraph.IsValid())
        {
            m_PlayableGraph.Destroy();
        }
    }
}
