using UnityEngine;
using UnityEngine.InputSystem;

public class DogStateMachine : MonoBehaviour
{
    public enum DogState
    {
        Idle,       // 기본 무애니메이션(default) 대기 상태
        Walk,       // 천천히 걷기 (배회 / 앉기 후 천천히 따라오기)
        FastWalk,   // 빠른 걸음 (배회)
        Run,        // 달리기 (배회 / 상호작용 1 부르기)
        Sit         // 앉기 (상호작용 2)
    }

    private enum BehaviorMode
    {
        NormalIdle,         // 평소 시작/복귀 시 잠깐 Idle -> Wander로 전환
        Wander,             // 평소 자유 배회 (walk <-> fastwalk <-> run, 플레이어 무시)
        CallApproach,       // 상호작용 1: 플레이어 위치로 Run으로 달려오는 중
        WaitingAtPlayer,    // 상호작용 1 완료: 플레이어 초근접 Idle 대기 (상호작용 2 가능)
        Sitting,            // 상호작용 2 완료: 앉아 있는 상태
        PostSitSlowFollow   // 상호작용 2 후 플레이어가 멀어졌을 때 일정 시간 천천히(Walk) 따라가기
    }

    [Header("현재 상태 (실시간 확인)")]
    [SerializeField] private DogState currentState = DogState.Idle;
    [SerializeField] private BehaviorMode currentMode = BehaviorMode.NormalIdle;
    public DogState CurrentState => currentState;

    [Header("VR 컨트롤러 상호작용 입력 (XR Interaction Simulator / OpenXR)")]
    [Tooltip("상호작용 1 (강아지 부르기): 왼손 X 버튼 (XR Simulator: Shift+1)")]
    public InputAction callDogAction = new InputAction(
        name: "CallDog",
        type: InputActionType.Button);

    [Tooltip("상호작용 2 (강아지 앉히기): 오른손 A 버튼 (XR Simulator: 1)")]
    public InputAction sitDogAction = new InputAction(
        name: "SitDog",
        type: InputActionType.Button);

    [Header("플레이어 및 컨트롤러 참조")]
    [Tooltip("비워두면 Main Camera(VR 헤드셋)를 자동으로 사용합니다.")]
    public Transform playerTarget;

    [Tooltip("강아지를 가리키는지 판별할 컨트롤러 Transform (비워두면 'Right Controller' 자동 탐색)")]
    public Transform rightControllerTransform;

    [Header("상호작용 1 (부르기) 설정")]
    [Tooltip("Run으로 달려와 플레이어에게 이 거리 안으로 바짝 붙으면 Idle 상태가 됩니다 (m)")]
    public float stopNearPlayerDistance = 1.15f;

    [Tooltip("부르기 후 Idle 대기 중에 플레이어가 이 거리 이상 멀어지면 다시 평소 배회로 돌아갑니다 (m)")]
    public float waitingLeaveDistance = 3.5f;

    [Header("상호작용 2 (가리키고 앉히기) 설정")]
    [Tooltip("앉히기 상호작용이 가능한 플레이어-강아지 최대 거리 (m)")]
    public float sitInteractRange = 2.5f;

    [Tooltip("컨트롤러가 강아지를 가리키고 있다고 인정하는 최대 각도 (도)")]
    public float pointAtDogMaxAngle = 25f;

    [Tooltip("앉은 상태에서 플레이어가 이 거리보다 멀어지면 천천히 따라가기 시작합니다 (m)")]
    public float sitLeaveDistance = 3.0f;

    [Tooltip("앉기 이후 플레이어를 천천히(Walk) 따라가는 유지 시간 (초)")]
    public float postSitFollowDuration = 5.0f;

    [Header("이동 속도 설정 (m/s)")]
    public float walkSpeed = 0.85f;
    public float fastWalkSpeed = 1.8f;
    public float runSpeed = 3.2f;
    public float speedSmoothRate = 4.5f;
    public float turnSpeed = 150f;

    [Header("자유 배회 (Wander) 설정")]
    [Tooltip("홈 위치 기준 자유롭게 돌아다닐 반경 (m)")]
    public float wanderRadius = 5.0f;

    [Tooltip("평소 Idle에서 Wander로 넘어가기 전 대기 시간 (초)")]
    public Vector2 normalIdleDuration = new Vector2(1.5f, 2.5f);

    [Tooltip("이동 방향을 자연스럽게 바꾸는 간격 (초)")]
    public Vector2 changeDirectionInterval = new Vector2(2.5f, 5.0f);

    [Tooltip("모델 정면 방향 보정 각도 (옆이나 뒤로 걸으면 90, -90, 180으로 변경)")]
    public float modelForwardAngleOffset = 0f;

    [Header("배회 상태 유지 시간 (초)")]
    public Vector2 walkDuration = new Vector2(4.0f, 7.5f);
    public Vector2 fastWalkDuration = new Vector2(2.5f, 5.0f);
    public Vector2 runDuration = new Vector2(1.8f, 3.5f);

    [Header("바닥 높이 보정")]
    [Tooltip("모델 피벗(중심)에서 발바닥까지의 높이를 자동으로 계산합니다.")]
    public bool autoDetectFootOffset = true;

    [Tooltip("수동 바닥 높이 오프셋 (기본 모델은 중심 피벗이라 약 0.33m)")]
    public float groundHeightOffset = 0.33f;

    private static readonly int SpeedHash = Animator.StringToHash("Speed");
    private static readonly int IsDefaultHash = Animator.StringToHash("IsDefault");
    private static readonly int IsSittingHash = Animator.StringToHash("IsSitting");

    private Animator m_Animator;
    private Renderer m_Renderer;
    private Vector3 m_HomePosition;
    private float m_FloorY;
    private float m_PivotToFootHeight;
    private float m_CurrentSpeed;
    private float m_ModeTimer;
    private float m_WanderStateTimer;
    private float m_DirectionTimer;
    private Vector3 m_TargetDirection;

    private void Awake()
    {
        m_Animator = GetComponentInChildren<Animator>();
        m_Renderer = GetComponentInChildren<Renderer>();
        if (m_Animator != null)
        {
            m_Animator.applyRootMotion = false;
            m_Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        }

        EnsureDefaultInputBindings();
    }

    private void EnsureDefaultInputBindings()
    {
        if (callDogAction.bindings.Count == 0)
        {
            // 상호작용 1 (왼손 X 버튼 / XR Simulator: Shift+1)
            callDogAction.AddBinding("<XRController>{LeftHand}/{PrimaryButton}");
        }

        if (sitDogAction.bindings.Count == 0)
        {
            // 상호작용 2 (오른손 A 버튼 / XR Simulator: 1)
            sitDogAction.AddBinding("<XRController>{RightHand}/{PrimaryButton}");
        }
    }

    private void OnEnable()
    {
        callDogAction.performed += OnCallDogPerformed;
        sitDogAction.performed += OnSitDogPerformed;
        callDogAction.Enable();
        sitDogAction.Enable();
    }

    private void OnDisable()
    {
        callDogAction.performed -= OnCallDogPerformed;
        sitDogAction.performed -= OnSitDogPerformed;
        callDogAction.Disable();
        sitDogAction.Disable();
    }

    private void Start()
    {
        ResolveReferences();

        m_PivotToFootHeight = ComputePivotToFootHeight();
        m_HomePosition = transform.position;
        m_FloorY = DetectFloorY(transform.position, transform.position.y - m_PivotToFootHeight);

        Vector3 pos = transform.position;
        pos.y = m_FloorY + m_PivotToFootHeight;
        transform.position = pos;

        m_TargetDirection = GetMoveForward();
        EnterNormalIdle();
    }

    private void ResolveReferences()
    {
        if (playerTarget == null && Camera.main != null)
            playerTarget = Camera.main.transform;

        if (rightControllerTransform == null)
        {
            GameObject rightCtrl = GameObject.Find("Right Controller");
            if (rightCtrl != null)
                rightControllerTransform = rightCtrl.transform;
        }
    }

    private void OnCallDogPerformed(InputAction.CallbackContext ctx)
    {
        CommandCallToPlayer();
    }

    private void OnSitDogPerformed(InputAction.CallbackContext ctx)
    {
        CommandSitIfPointing();
    }

    /// <summary>
    /// 상호작용 1 (강아지 부르기):
    /// 강아지가 Run 상태로 플레이어 위치로 달려오고, 아주 가까이 붙으면 Idle 상태가 됩니다.
    /// </summary>
    public void CommandCallToPlayer()
    {
        ResolveReferences();
        if (playerTarget == null) return;

        float dist = GetFlatDistanceToPlayer();
        if (dist <= stopNearPlayerDistance)
        {
            EnterWaitingAtPlayer();
            return;
        }

        currentMode = BehaviorMode.CallApproach;
        m_CurrentSpeed = runSpeed;
        SetAnimState(DogState.Run);
    }

    /// <summary>
    /// 상호작용 2 (강아지 앉히기):
    /// 플레이어 주변에 강아지가 Idle 상태로 있고, 컨트롤러로 강아지를 가리킬 때 Idle -> Sit 전환.
    /// </summary>
    public void CommandSitIfPointing()
    {
        ResolveReferences();

        if (currentState != DogState.Idle)
        {
            Debug.Log($"[DogStateMachine] 앉기 실패: 강아지가 Idle 상태가 아닙니다 (현재: {currentState}). 먼저 부르기로 가까이 불러주세요.");
            return;
        }

        float dist = GetFlatDistanceToPlayer();
        if (dist > sitInteractRange)
        {
            Debug.Log($"[DogStateMachine] 앉기 실패: 강아지가 플레이어 주변에 없습니다 (거리: {dist:F2}m > {sitInteractRange:F2}m).");
            return;
        }

        if (!IsControllerPointingAtDog())
        {
            Debug.Log("[DogStateMachine] 앉기 실패: 컨트롤러로 강아지를 가리킨 상태에서 눌러주세요.");
            return;
        }

        currentMode = BehaviorMode.Sitting;
        m_CurrentSpeed = 0f;
        SetAnimState(DogState.Sit);
        FacePlayer();
    }

    private bool IsControllerPointingAtDog()
    {
        Transform pointer = rightControllerTransform != null ? rightControllerTransform : playerTarget;
        if (pointer == null) return true;

        // 1. 컨트롤러 방향 SphereCast로 강아지 콜라이더 적중 확인
        float castDist = sitInteractRange + 2.0f;
        if (Physics.SphereCast(pointer.position, 0.35f, pointer.forward, out RaycastHit hit, castDist, ~0, QueryTriggerInteraction.Ignore))
        {
            if (hit.transform.IsChildOf(transform))
                return true;
        }

        // 2. 컨트롤러 정면과 강아지 중심 간 각도 체크 (VR 조작 편의성 보완)
        Vector3 dogCenter = m_Renderer != null ? m_Renderer.bounds.center : transform.position;
        Vector3 toDog = (dogCenter - pointer.position).normalized;
        return Vector3.Angle(pointer.forward, toDog) <= pointAtDogMaxAngle;
    }

    private void Update()
    {
        ResolveReferences();
        float distToPlayer = GetFlatDistanceToPlayer();

        switch (currentMode)
        {
            case BehaviorMode.NormalIdle:
                // 평소 시작/복귀 시 잠깐 Idle -> Wander(walk, fastwalk, run)로 진입
                m_ModeTimer -= Time.deltaTime;
                if (m_ModeTimer <= 0f)
                {
                    EnterWander();
                }
                break;

            case BehaviorMode.Wander:
                // 평소 자유 배회: 플레이어 위치와 무관하게 walk <-> fastwalk <-> run
                m_WanderStateTimer -= Time.deltaTime;
                if (m_WanderStateTimer <= 0f)
                {
                    ChooseNextWanderState();
                }

                m_DirectionTimer -= Time.deltaTime;
                if (m_DirectionTimer <= 0f)
                {
                    PickNewDirection(false);
                }
                break;

            case BehaviorMode.CallApproach:
                // 상호작용 1: 플레이어 위치로 Run 이동 -> 엄청 가까이 붙었을 때만 Idle
                if (distToPlayer <= stopNearPlayerDistance)
                {
                    m_HomePosition = transform.position;
                    EnterWaitingAtPlayer();
                }
                else if (currentState != DogState.Run)
                {
                    SetAnimState(DogState.Run);
                }
                break;

            case BehaviorMode.WaitingAtPlayer:
                // 상호작용 1 완료 후 플레이어 옆에서 Idle 대기 (상호작용 2 가능)
                FacePlayer();
                if (distToPlayer > waitingLeaveDistance)
                {
                    EnterNormalIdle();
                }
                break;

            case BehaviorMode.Sitting:
                // 상호작용 2 완료 후 앉아 있음 -> 플레이어가 거리에서 벗어나면 일정 시간 천천히 따라감
                FacePlayer();
                if (distToPlayer > sitLeaveDistance)
                {
                    currentMode = BehaviorMode.PostSitSlowFollow;
                    m_ModeTimer = postSitFollowDuration;
                    SetAnimState(DogState.Walk);
                }
                break;

            case BehaviorMode.PostSitSlowFollow:
                // 상호작용 2 이후 일정 시간 동안 천천히(Walk) 따라가다가 -> 평소 상태(Idle -> Wander)로 복귀
                if (currentState != DogState.Walk)
                    SetAnimState(DogState.Walk);

                m_ModeTimer -= Time.deltaTime;
                if (m_ModeTimer <= 0f)
                {
                    m_HomePosition = transform.position;
                    EnterNormalIdle();
                }
                break;
        }

        UpdateMovementAndRotation();
        UpdateAnimatorParameters();
    }

    private void EnterNormalIdle()
    {
        currentMode = BehaviorMode.NormalIdle;
        m_ModeTimer = Random.Range(normalIdleDuration.x, normalIdleDuration.y);
        m_CurrentSpeed = 0f;
        SetAnimState(DogState.Idle);
    }

    private void EnterWander()
    {
        currentMode = BehaviorMode.Wander;
        SetAnimState(DogState.Walk);
        m_WanderStateTimer = Random.Range(walkDuration.x, walkDuration.y);
        PickNewDirection(false);
    }

    private void EnterWaitingAtPlayer()
    {
        currentMode = BehaviorMode.WaitingAtPlayer;
        m_CurrentSpeed = 0f;
        SetAnimState(DogState.Idle);
        FacePlayer();
    }

    private void ChooseNextWanderState()
    {
        float roll = Random.value;

        switch (currentState)
        {
            case DogState.Walk:
                if (roll < 0.45f)
                {
                    SetAnimState(DogState.Walk);
                    m_WanderStateTimer = Random.Range(walkDuration.x, walkDuration.y);
                }
                else
                {
                    SetAnimState(DogState.FastWalk);
                    m_WanderStateTimer = Random.Range(fastWalkDuration.x, fastWalkDuration.y);
                }
                break;

            case DogState.FastWalk:
                if (roll < 0.50f)
                {
                    SetAnimState(DogState.Walk);
                    m_WanderStateTimer = Random.Range(walkDuration.x, walkDuration.y);
                }
                else if (roll < 0.85f)
                {
                    SetAnimState(DogState.Run);
                    m_WanderStateTimer = Random.Range(runDuration.x, runDuration.y);
                }
                else
                {
                    SetAnimState(DogState.FastWalk);
                    m_WanderStateTimer = Random.Range(fastWalkDuration.x, fastWalkDuration.y);
                }
                break;

            case DogState.Run:
                if (roll < 0.75f)
                {
                    SetAnimState(DogState.FastWalk);
                    m_WanderStateTimer = Random.Range(fastWalkDuration.x, fastWalkDuration.y);
                }
                else
                {
                    SetAnimState(DogState.Walk);
                    m_WanderStateTimer = Random.Range(walkDuration.x, walkDuration.y);
                }
                break;

            default:
                SetAnimState(DogState.Walk);
                m_WanderStateTimer = Random.Range(walkDuration.x, walkDuration.y);
                break;
        }
    }

    private void SetAnimState(DogState state)
    {
        currentState = state;
    }

    private void UpdateMovementAndRotation()
    {
        float targetSpeed = GetTargetSpeedForState(currentState);
        bool movingToPlayer = currentMode == BehaviorMode.CallApproach || currentMode == BehaviorMode.PostSitSlowFollow;

        if (movingToPlayer && playerTarget != null)
        {
            Vector3 toPlayer = playerTarget.position - transform.position;
            toPlayer.y = 0f;
            if (toPlayer.sqrMagnitude > 0.05f)
                m_TargetDirection = toPlayer.normalized;
        }

        if (targetSpeed > 0.01f)
        {
            Vector3 moveDir = GetMoveForward();
            Vector3 nextPos = transform.position + moveDir * (m_CurrentSpeed * Time.deltaTime);

            Vector2 offsetFromHome = new Vector2(nextPos.x - m_HomePosition.x, nextPos.z - m_HomePosition.z);
            bool outOfRadius = !movingToPlayer && offsetFromHome.magnitude > wanderRadius;
            bool obstacleAhead = IsObstacleAhead(moveDir);
            bool floorAhead = HasFloorAhead(nextPos, out float detectedFloorY);

            if (outOfRadius || obstacleAhead || !floorAhead)
            {
                if (movingToPlayer && obstacleAhead)
                {
                    m_TargetDirection = (Quaternion.Euler(0f, 55f, 0f) * moveDir).normalized;
                }
                else
                {
                    PickNewDirection(true);
                    targetSpeed = Mathf.Min(targetSpeed, walkSpeed);
                }
            }
            else
            {
                m_FloorY = Mathf.Lerp(m_FloorY, detectedFloorY, Time.deltaTime * 10f);
                nextPos.y = m_FloorY + m_PivotToFootHeight;
                transform.position = nextPos;
            }
        }
        else
        {
            Vector3 pos = transform.position;
            pos.y = m_FloorY + m_PivotToFootHeight;
            transform.position = pos;
        }

        m_CurrentSpeed = Mathf.MoveTowards(m_CurrentSpeed, targetSpeed, speedSmoothRate * Time.deltaTime);

        if (m_TargetDirection.sqrMagnitude > 0.001f)
        {
            Quaternion targetMoveRot = Quaternion.LookRotation(m_TargetDirection, Vector3.up);
            Quaternion targetModelRot = targetMoveRot * Quaternion.Euler(0f, -modelForwardAngleOffset, 0f);
            float effectiveTurn = (currentState == DogState.Run) ? turnSpeed * 1.6f : turnSpeed;
            transform.rotation = Quaternion.RotateTowards(transform.rotation, targetModelRot, effectiveTurn * Time.deltaTime);
        }
    }

    private void UpdateAnimatorParameters()
    {
        if (m_Animator == null) return;

        bool isIdle = currentState == DogState.Idle;
        bool isSitting = currentState == DogState.Sit;

        m_Animator.SetBool(IsDefaultHash, isIdle);
        m_Animator.SetBool(IsSittingHash, isSitting);
        m_Animator.SetFloat(SpeedHash, (isIdle || isSitting) ? 0f : m_CurrentSpeed);
    }

    private float GetTargetSpeedForState(DogState state)
    {
        switch (state)
        {
            case DogState.Walk: return walkSpeed;
            case DogState.FastWalk: return fastWalkSpeed;
            case DogState.Run: return runSpeed;
            default: return 0f;
        }
    }

    private void FacePlayer()
    {
        if (playerTarget == null) return;
        Vector3 toPlayer = playerTarget.position - transform.position;
        toPlayer.y = 0f;
        if (toPlayer.sqrMagnitude > 0.05f)
            m_TargetDirection = toPlayer.normalized;
    }

    private float GetFlatDistanceToPlayer()
    {
        if (playerTarget == null) return float.MaxValue;
        Vector3 diff = playerTarget.position - transform.position;
        diff.y = 0f;
        return diff.magnitude;
    }

    private float ComputePivotToFootHeight()
    {
        float fallback = groundHeightOffset * Mathf.Max(0.01f, transform.lossyScale.y);
        if (!autoDetectFootOffset || m_Renderer == null)
            return fallback;

        float measured = transform.position.y - m_Renderer.bounds.min.y;
        if (measured > 0.05f && measured < 1.5f)
            return measured;

        return fallback;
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
                float randomAngle = Random.Range(-50f, 50f);
                m_TargetDirection = (Quaternion.Euler(0f, randomAngle, 0f) * toHome.normalized).normalized;
                return;
            }
        }

        float deltaAngle = Random.Range(-110f, 110f);
        m_TargetDirection = (Quaternion.Euler(0f, deltaAngle, 0f) * GetMoveForward()).normalized;
    }

    private bool IsObstacleAhead(Vector3 moveDir)
    {
        Vector3 rayOrigin = new Vector3(transform.position.x, m_FloorY + 0.30f, transform.position.z);
        if (Physics.SphereCast(rayOrigin, 0.18f, moveDir, out RaycastHit hit, 0.70f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!hit.transform.IsChildOf(transform))
                return true;
        }
        return false;
    }

    private bool HasFloorAhead(Vector3 checkPos, out float floorY)
    {
        Vector3 rayOrigin = new Vector3(checkPos.x, m_FloorY + 0.9f, checkPos.z);
        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, 1.8f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!hit.transform.IsChildOf(transform))
            {
                floorY = hit.point.y;
                return true;
            }
        }
        floorY = m_FloorY;
        return true;
    }

    private float DetectFloorY(Vector3 pos, float fallbackY)
    {
        Vector3 rayOrigin = new Vector3(pos.x, pos.y + 1.0f, pos.z);
        if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit hit, 3.0f, ~0, QueryTriggerInteraction.Ignore))
        {
            if (!hit.transform.IsChildOf(transform))
                return hit.point.y;
        }
        return fallbackY;
    }
}
