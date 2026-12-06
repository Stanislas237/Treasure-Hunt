using UnityEngine;
using System.Collections;

/// <summary>
/// IA du mode solo. Elle décide toutes les DecisionInterval secondes et n'avance que sur du sol sûr
/// (sondes verticales devant elle) : elle ne tombe plus dans le vide, sans dépendre d'un NavMesh.
/// Les attaques sont conditionnées à la portée, à l'orientation et à un temps de récupération.
/// </summary>
public class Ennemy : Entity
{
    // Distances en mètres (comparées au carré, voir FlatSqrDistance)
    private const float AttackRange = GameRules.SwordRange;   // portée de l'épée
    private const float PunchReach = GameRules.PunchRange + 0.3f; // + rayon de la cible : le poing touche à ~1 m
    private const float EscapeRange = 4.5f;
    private const float BowMinRange = 3f;
    private const float BowMaxRange = 10f;

    private const float DecisionInterval = 0.25f;
    private const float JumpCooldown = 1f;
    private const float ArrowAlertDuration = 1f;

    // Temps de récupération entre deux attaques de l'IA (secondes, tirés au hasard dans l'intervalle).
    // Le poing demande plus long : il étourdit la cible 1,37 s pour un clip de 1,10 s.
    private const float MeleeCooldownMin = 1.2f, MeleeCooldownMax = 2.2f;
    private const float PunchCooldownMin = 2f, PunchCooldownMax = 3f;
    private const float BowCooldownMin = 1.5f, BowCooldownMax = 2.5f;

    // Sondes de sol : on vérifie le sol tous les ProbeStep mètres jusqu'à ProbeDistance
    private const float ProbeStep = 1f;
    private const float ProbeDistance = 3f;
    private const float MaxDrop = 1.2f;
    private static readonly float[] ProbeAngles = { 0f, 45f, -45f, 90f, -90f, 135f, -135f, 180f };

    // Détection de blocage : peu de progression pendant StuckDelay secondes alors qu'on veut avancer
    private const float StuckDelay = 1f;
    private const float StuckMinMove = 0.3f;

    private float lastJumpTime;
    private float nextAttackTime;
    private float arrowAlertUntil;
    private float forcedUntil;
    private float ignoreTreasureUntil;
    private float stuckSince = -1f;
    private Vector3 stuckPosition;
    private Vector2 forcedDirection;
    private Transform closestTreasure;
    private Transform ignoredTreasure;
    private bool isDodging;
    private bool isJumping;

    /// <summary>Vrai pendant ArrowAlertDuration après qu'un tir a visé l'IA (renseigné par Entity.LaunchArrow).</summary>
    public bool PlayerIsShootingBow
    {
        get => Time.time < arrowAlertUntil;
        set => arrowAlertUntil = value ? Time.time + ArrowAlertDuration : 0f;
    }

    [SerializeField]
    private Transform player;

    protected override bool Start()
    {
        base.Start();
        InvokeRepeating(nameof(MakeDecision), 0f, DecisionInterval);
        InvokeRepeating(nameof(ThrowTrap), 10f, 10f);
        return true;
    }

    private void OnDisable() => CancelInvoke();

    // Le piège est posé derrière l'IA : inutile s'il n'y a personne à proximité
    private void ThrowTrap()
    {
        if (player != null && FlatSqrDistance(player.position) <= 64f)
            ThrowTrap(Random.Range(0, 2) == 0 ? "Mud" : "Spike");
    }

    private void MakeDecision()
    {
        if (isDodging || player == null)
            return;

        if (isJumping)
        {
            if (!controller.isGrounded)
                return;
            isJumping = false;
        }

        if (IsBusy)
        {
            stuckSince = -1f;
            return;
        }

        // Contournement en cours après un blocage
        if (Time.time < forcedUntil)
        {
            MoveSafe(forcedDirection * 0.75f);
            return;
        }

        if (IsStuck())
        {
            StartSidestep();
            return;
        }

        if (CheckForJump())
            return;

        // Priorité 1 : esquiver une flèche qui vient de partir
        if (PlayerIsShootingBow)
        {
            StartCoroutine(Dodge());
            return;
        }

        // Priorité 2 : aller chercher le trésor le plus proche
        FindClosestTreasure();
        if (closestTreasure != null)
        {
            MoveSafe(GetDirectionTo(closestTreasure.position));
            return;
        }

        // Priorité 3 : comportement de combat selon l'arme
        float sqrDistance = FlatSqrDistance(player.position);
        switch (CurrentWeapon)
        {
            case "Sword":
                DecideSword(sqrDistance);
                break;
            case "Bow":
                DecideBow(sqrDistance);
                break;
            default:
                DecideUnarmed(sqrDistance);
                break;
        }
    }

    private void DecideUnarmed(float sqrDistance)
    {
        if (sqrDistance <= PunchReach * PunchReach)
        {
            if (Time.time >= nextAttackTime)
                AttackPlayer(PunchCooldownMin, PunchCooldownMax);
            else
                Escape();
        }
        else if (sqrDistance <= EscapeRange * EscapeRange)
            Escape();
        else
            StopMove();
    }

    private void DecideSword(float sqrDistance)
    {
        if (sqrDistance > AttackRange * AttackRange)
            MoveSafe(GetDirectionTo(player.position)); // vitesse pleine : à 75 % l'IA ne rattrapait pas un joueur qui recule
        else if (Time.time >= nextAttackTime)
            AttackPlayer(MeleeCooldownMin, MeleeCooldownMax);
        else
            StopMove();
    }

    private void DecideBow(float sqrDistance)
    {
        if (sqrDistance < BowMinRange * BowMinRange)
            Escape(); // l'arc se joue à distance
        else if (sqrDistance > BowMaxRange * BowMaxRange)
            MoveSafe(GetDirectionTo(player.position));
        else if (Time.time >= nextAttackTime)
            AttackPlayer(BowCooldownMin, BowCooldownMax);
        else
            StopMove();
    }

    /// <summary>S'arrête, fait face à la cible puis attaque : la glissade pendant l'attaque et les coups dans le vide disparaissent.</summary>
    private void AttackPlayer(float cooldownMin, float cooldownMax)
    {
        StopMove();
        FaceTarget();
        Attack();
        nextAttackTime = Time.time + Random.Range(cooldownMin, cooldownMax);
    }

    private void FaceTarget()
    {
        Vector3 direction = player.position - transform.position;
        direction.y = 0f;
        if (direction.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(direction);
    }

    private void FindClosestTreasure()
    {
        float closestSqr = Mathf.Infinity;
        closestTreasure = null;
        bool ignoring = Time.time < ignoreTreasureUntil;

        foreach (Transform treasure in GameManager.Instance.SpawnedTreasures)
        {
            if (treasure == null || (ignoring && treasure == ignoredTreasure))
                continue;

            float sqr = FlatSqrDistance(treasure.position);
            if (sqr < closestSqr)
            {
                closestSqr = sqr;
                closestTreasure = treasure;
            }
        }
    }

    private float FlatSqrDistance(Vector3 position)
    {
        Vector3 delta = position - transform.position;
        delta.y = 0f;
        return delta.sqrMagnitude;
    }

    private Vector2 GetDirectionTo(Vector3 targetPosition)
    {
        Vector3 direction = targetPosition - transform.position;
        return new Vector2(direction.x, direction.z).normalized;
    }

    private IEnumerator Dodge()
    {
        isDodging = true;
        arrowAlertUntil = 0f;

        // Déplacement latéral, du côté où il y a du sol
        Vector2 toPlayer = GetDirectionTo(player.position);
        Vector2 side = new Vector2(-toPlayer.y, toPlayer.x) * (Random.value > 0.5f ? 1f : -1f);
        if (!IsDirectionSafe(side))
            side = -side;
        bool canDodge = IsDirectionSafe(side);

        float timer = 0f;
        while (timer < 0.5f)
        {
            if (canDodge)
                InitMove(side * 0.75f);
            timer += Time.deltaTime;
            yield return null;
        }

        isDodging = false;
    }

    private void Escape() => MoveSafe(-GetDirectionTo(player.position));

    // ------------------------------------------------------------------ Terrain

    /// <summary>Avance vers "desired" si le sol est sûr, sinon vers la direction sûre la plus proche, sinon s'arrête.</summary>
    private void MoveSafe(Vector2 desired)
    {
        float magnitude = Mathf.Min(1f, desired.magnitude);
        if (magnitude < 0.01f)
        {
            StopMove();
            return;
        }

        Vector2 direction = desired.normalized;
        if (!IsDirectionSafe(direction))
            direction = FindSafeDirection(direction);

        if (direction == Vector2.zero)
        {
            StopMove();
            return;
        }
        InitMove(direction * magnitude);
    }

    private Vector2 FindSafeDirection(Vector2 preferred)
    {
        foreach (float angle in ProbeAngles)
        {
            Vector2 candidate = Rotate(preferred, angle);
            if (IsDirectionSafe(candidate))
                return candidate;
        }
        return Vector2.zero;
    }

    /// <summary>Du sol existe-t-il tout le long de la direction, sans chute de plus de MaxDrop ? (triggers ignorés)</summary>
    private bool IsDirectionSafe(Vector2 direction)
    {
        Vector3 flat = new(direction.x, 0f, direction.y);
        for (float distance = ProbeStep; distance <= ProbeDistance + 0.01f; distance += ProbeStep)
        {
            Vector3 origin = transform.position + flat * distance + Vector3.up * 1.5f;
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 1.5f + MaxDrop + 1f, ~0, QueryTriggerInteraction.Ignore))
                return false;
            if (hit.point.y < transform.position.y - MaxDrop)
                return false;
        }
        return true;
    }

    private static Vector2 Rotate(Vector2 v, float degrees)
    {
        float rad = degrees * Mathf.Deg2Rad;
        float cos = Mathf.Cos(rad), sin = Mathf.Sin(rad);
        return new Vector2(v.x * cos - v.y * sin, v.x * sin + v.y * cos);
    }

    // ------------------------------------------------------------------ Blocages et sauts

    private bool IsStuck()
    {
        Vector3 flatInput = new(movementInput.x, 0f, movementInput.z);
        if (flatInput.sqrMagnitude < 0.01f)
        {
            stuckSince = -1f;
            return false;
        }

        Vector3 flatPosition = new(transform.position.x, 0f, transform.position.z);
        if (stuckSince < 0f || (flatPosition - stuckPosition).sqrMagnitude > StuckMinMove * StuckMinMove)
        {
            stuckPosition = flatPosition;
            stuckSince = Time.time;
            return false;
        }
        return Time.time - stuckSince >= StuckDelay;
    }

    /// <summary>Bloquée : le trésor visé est ignoré un moment et l'IA contourne l'obstacle par le côté.</summary>
    private void StartSidestep()
    {
        stuckSince = -1f;
        if (closestTreasure != null)
        {
            ignoredTreasure = closestTreasure;
            ignoreTreasureUntil = Time.time + 4f;
        }

        Vector2 heading = new Vector2(movementInput.x, movementInput.z).normalized;
        forcedDirection = new Vector2(-heading.y, heading.x) * (Random.value > 0.5f ? 1f : -1f);
        forcedUntil = Time.time + 0.7f;
        MoveSafe(forcedDirection * 0.75f);
    }

    private bool CheckForJump()
    {
        if (!controller.isGrounded || Time.time - lastJumpTime < JumpCooldown)
            return false;

        Vector3 direction = new(movementInput.x, 0f, movementInput.z);
        if (direction.sqrMagnitude < 0.01f)
            return false;

        // Obstacle devant, dans la direction réelle du déplacement. Les triggers (pièces, pièges, flèches) et les joueurs sont ignorés.
        Ray ray = new(transform.position + Vector3.up * 0.35f, direction.normalized);
        if (Physics.Raycast(ray, out RaycastHit hit, 1f, ~0, QueryTriggerInteraction.Ignore) && !hit.collider.CompareTag("Player"))
        {
            lastJumpTime = Time.time;
            isJumping = true;
            Jump();
            return true;
        }
        return false;
    }

    public override string GetName() => "Computer";
}
