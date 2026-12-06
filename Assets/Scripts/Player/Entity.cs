using UnityEngine;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

public abstract class Entity : MonoBehaviour
{
    private static readonly int TrapFadeOutHash = Animator.StringToHash("TrapFadeOut");
    private static readonly WaitForSeconds _waitForSeconds3 = new(3f);

    /// <summary>
    /// Player's speed settings.
    /// </summary>
    protected float speed = GameRules.MoveSpeed;
    /// <summary>
    /// Player's rotation speed settings.
    /// </summary>
    protected float rotationSpeed = 5f;
    /// <summary>
    /// Player jump settings.
    /// </summary>
    protected float jumpForce = .5f;
    /// <summary>
    /// Player's gravity settings.
    /// </summary>
    protected const int gravity = 10;
    /// <summary>
    /// Player's character controller.
    /// </summary>
    protected CharacterController controller;
    /// <summary>
    /// Weapon currently equipped by the player.
    /// </summary>
    private Weapon weapon = Weapon.None;
    protected string CurrentWeapon => weapon.ToString(); // Retourne le nom de l'arme actuelle
    /// <summary>
    /// The arrow prefab to be instantiated when the player uses a bow.
    /// </summary>
    public static GameObject ArrowPrefab;
    /// <summary>
    /// Player's points.
    /// </summary>
    private int _points;
    public int BonusPoints
    {
        get => nPlayer == null ? _points : nPlayer.BonusPoints;
        protected set
        {
            if (nPlayer == null)
                _points = value;
            else
                nPlayer.BonusPoints = value;
        }
    }
    /// <summary>
    /// The input for player movement.
    /// </summary>
    protected Vector3 movementInput;
    protected Vector3 previousPosition;
    /// <summary>
    /// The velocity of the player's movement.
    /// </summary>
    protected Vector3 movementVelocity => (transform.position - previousPosition) / Time.deltaTime;
    /// <summary>
    /// Animation controller for player actions.
    /// </summary>
    protected Animator animator;
    /// <summary>
    /// Dictionary to manage player states and their animations.
    /// </summary>
    private readonly Dictionary<string, bool> states = new()
    {
        { "Run", false },
        { "Walk", false },
        { "Hit", false },
        { "Attack", false },
        { "Mud", false },
        { "Slow", false },
    };
    /// <summary>
    /// Dictionary to manage player trap quantities.
    /// </summary>
    protected Dictionary<string, int> trapQuantities = new()
    {
        { "Mud", 1 },
        { "Spike", 1 },
    };

    /// <summary>
    /// The mud and spike game objects for the player.
    /// </summary>
    public static GameObject MudPrefab;

    public static GameObject SpikePrefab;

    /// <summary>
    /// The sword and bow game objects for the player.
    /// </summary>
    private GameObject Sword;
    private GameObject Bow;

    [HideInInspector]
    public NPlayer nPlayer;

    protected float verticalVelocity;
    private float lastGroundedTime;
    private const float GroundGraceTime = 0.15f;  // on peut encore sauter/attaquer 0,15 s après avoir quitté le sol
    private const float WalkSpeedFactor = 1f;   // vitesse avec l'arc
    private bool CanActOnGround => Time.time - lastGroundedTime <= GroundGraceTime;

    /// <summary>Vrai pendant une attaque, un coup reçu ou la boue : les nouvelles entrées de déplacement sont différées.</summary>
    protected bool IsBusy => states["Attack"] || states["Hit"] || states["Mud"];

    private Vector2 desiredInput;      // dernière direction demandée (même ignorée pendant IsBusy) : reprise à la fin de l'action
    private int currentAnimHash;
    private Coroutine resetRoutine;
    private Coroutine actionRoutine;
    private Coroutine hitSoundRoutine;

    protected virtual bool Start()
    {
        GameManager.Instance.Players.Add(this);

        // Weapons held
        Sword = transform.GetComponentsInChildren<Transform>().FirstOrDefault(child => child.name == "Sword")?.gameObject;
        Bow = transform.GetComponentsInChildren<Transform>().FirstOrDefault(child => child.name == "Bow")?.gameObject;
        Sword.SetActive(weapon == Weapon.Sword); // Start with the sword hidden or shown based on the weapon
        Bow.SetActive(weapon == Weapon.Bow); // Start with the bow hidden or shown based on the weapon

        TryGetComponent(out controller);
        TryGetComponent(out animator);

        if (TryGetComponent(out nPlayer))
            if (!nPlayer.IsLocalPlayer)
            {
                enabled = false;
                return false;
            }

        // Load the trap prefabs
        if (MudPrefab == null)
            MudPrefab = Resources.Load<GameObject>("Props/Traps/Mud/Mud");
        if (SpikePrefab == null)
            SpikePrefab = Resources.Load<GameObject>("Props/Traps/SpikeTrap/SpikeTrap");
        if (ArrowPrefab == null)
            ArrowPrefab = Resources.Load<GameObject>("Props/Arrow/Arrow");
        return true;
    }

    private void PlayAnimation(int hash)
    {
        // Les animations en boucle ne sont pas relancées si elles jouent déjà : évite les redémarrages
        // et l'envoi réseau inutile à chaque InitMove (le joystick l'appelle à chaque frame).
        bool looping = hash == AnimIds.hashes[0] || hash == AnimIds.hashes[1] || hash == AnimIds.hashes[2];
        if (looping && hash == currentAnimHash)
            return;

        currentAnimHash = hash;
        animator?.Play(hash);
        nPlayer?.CmdSetAnim(hash);
    }

    /// <summary>Une seule coroutine de fin d'action à la fois : une ancienne ne peut plus couper une action plus récente.</summary>
    private void RestartReset(float seconds)
    {
        if (resetRoutine != null)
            StopCoroutine(resetRoutine);
        resetRoutine = StartCoroutine(ResetAnimator(seconds));
    }

    /// <summary>Interrompt l'attaque en cours (dégâts, tir et son à venir) et sa fin programmée.</summary>
    private void CancelAction()
    {
        if (actionRoutine != null)
        {
            StopCoroutine(actionRoutine);
            actionRoutine = null;
        }
        if (resetRoutine != null)
        {
            StopCoroutine(resetRoutine);
            resetRoutine = null;
        }
    }

    protected IEnumerator ResetAnimator(float seconds)
    {
        yield return new WaitForSeconds(seconds);

        animator.speed = 1;
        states["Attack"] = false;
        states["Hit"] = false;
        if (desiredInput != Vector2.zero && !states["Mud"])
        {
            ApplyMove(desiredInput); // la direction est toujours demandée : on reprend le déplacement
            yield break;
        }
        if (states["Run"])
            PlayAnimation(AnimIds.hashes[1]);
        else if (states["Walk"])
            PlayAnimation(AnimIds.hashes[2]);
        else
            PlayAnimation(AnimIds.hashes[0]);
    }

    private void ResetPos()
    {
        controller.enabled = false; // Désactiver le CharacterController pour éviter les problèmes de collision            
        transform.position = new Vector3(GameRules.ArenaCenterX, GameRules.RespawnHeight, GameRules.ArenaCenterZ); // Réinitialiser la position du joueur
        verticalVelocity = 0f; // sinon la vitesse de chute accumulée est conservée après la réapparition
        AddPoints(-GameRules.FallPenalty); // Pénalité de points pour la mort
        controller.enabled = true; // Réactiver le CharacterController
    }

    private void Update()
    {
        if (transform.position.y <= GameRules.FallY)
        {
            ResetPos();
            return;
        }

        previousPosition = transform.position;

        if (!(movementInput.x == 0 && movementInput.z == 0))
            transform.rotation = Quaternion.Slerp(transform.rotation, Quaternion.LookRotation(new(movementInput.x, 0, movementInput.z)), rotationSpeed * Time.deltaTime);

        // 2. Dans Update() : remplacez de "if (controller.isGrounded && movementInput.y < 0)" jusqu'à controller.Move(...)
        if (controller.isGrounded && verticalVelocity <= 0)
        {
            lastGroundedTime = Time.time;
            verticalVelocity = -speed;                      // petite poussée : garde le contact avec le sol
        }
        verticalVelocity -= gravity * speed * Time.deltaTime; // même gravité effective qu'avant en course

        float i = states["Mud"] ? 0.4f : states["Walk"] ? WalkSpeedFactor : 1f;
        if (states["Slow"]) i /= 2;

        Vector3 move = new Vector3(movementInput.x, 0, movementInput.z) * (i * speed);
        move.y = verticalVelocity;                          // la vitesse verticale n'est plus multipliée par i
        if (controller.enabled)
            controller.Move(move * Time.deltaTime);
    }

    private Transform FindTargetInView(float viewAngle = GameRules.BowAngle, float viewDistance = GameRules.BowRange)
    {
        Collider[] colliders = Physics.OverlapSphere(transform.position, viewDistance); // Détection dans un rayon
        Transform bestTarget = null;
        float bestAngle = viewAngle; // Angle maximal autorisé

        foreach (Collider col in colliders)
        {
            if (!col.CompareTag("Player") || col.transform == transform)
                continue; // Ignorer les objets qui ne sont pas des joueurs ou soi-même

            Vector3 directionToTarget = (col.transform.position - transform.position).normalized;
            float angle = Vector3.Angle(transform.forward, directionToTarget);
            if (angle < viewAngle * 0.5f && angle < bestAngle) // Si la cible est bien devant
            {
                bestTarget = col.transform; // Cible potentielle
                bestAngle = angle; // Garder la meilleure cible dans le champ de vision
            }
        }
        return bestTarget; // Retourner la meilleure cible ou null
    }

    private List<Transform> FindTargetsInView(float viewAngle = GameRules.SwordAngle, float viewDistance = GameRules.SwordRange)
    {
        Collider[] colliders = Physics.OverlapSphere(transform.position, viewDistance); // Détection dans un rayon
        List<Transform> targets = new();
        foreach (Collider col in colliders)
        {
            if (!col.CompareTag("Player") || col.transform == transform)
                continue; // Ignorer les objets qui ne sont pas des joueurs ou soi-même

            float angle = Vector3.Angle(transform.forward, (col.transform.position - transform.position).normalized);
            if (angle < viewAngle * 0.5f)
                targets.Add(col.transform); // Ajouter la cible si elle est dans le champ de vision
        }
        return targets;
    }

    private void FireArrow(Transform target, float predictionTime)
    {
        var targetPosition = target ? target.position + Vector3.up * 0.5f : transform.position + transform.forward * 50; // Si pas de cible, tirer droit devant
        var arrowDirection = targetPosition - transform.position;
        var arrowPosition = transform.position + Vector3.up * 0.5f;
        var arrowRotation = Quaternion.LookRotation(arrowDirection) * Quaternion.Euler(0, 90f, 0);
        
        // Instancier la flèche et lui appliquer une "force"
        if (nPlayer == null)
            Instantiate(ArrowPrefab, arrowPosition, arrowRotation).AddComponent<Arrow>().Initialize(targetPosition + arrowDirection * 20, this);
        else
            nPlayer.CmdSpawnArrow();
    }

    public virtual void EquipWeapon(string newWeapon)
    {
        switch (newWeapon)
        {
            case "Bow":
                weapon = Weapon.Bow;
                Bow.SetActive(true); // Activer le modèle de l'arc
                Sword.SetActive(false); // Désactiver le modèle de l'épée
                break;
            case "Sword":
                weapon = Weapon.Sword;
                Bow.SetActive(false); // Désactiver le modèle de l'arc
                Sword.SetActive(true); // Activer le modèle de l'épée
                break;
            default:
                weapon = Weapon.None;
                Bow.SetActive(false); // Désactiver le modèle de l'arc
                Sword.SetActive(false); // Désactiver le modèle de l'épée
                break;
        }
    }

    private void ReleaseArrow()
    {
        if (weapon != Weapon.Bow || (nPlayer && !nPlayer.IsLocalPlayer))
            return;

        var t = FindTargetInView();
        if (t != null && t.TryGetComponent(out Ennemy e))
            e.PlayerIsShootingBow = true; // Indiquer que le joueur tire une flèche
        FireArrow(t, 0.5f); // Tirer une flèche
    }

    private void StrikeSword()
    {
        if (weapon != Weapon.Sword || (nPlayer && !nPlayer.IsLocalPlayer))
            return;
        if (nPlayer != null) 
        { 
            nPlayer.SendSwordAttack(); 
            return; 
        }   // multijoueur : le serveur décide

        foreach (Transform target in FindTargetsInView())
            if (target.TryGetComponent(out Entity e)) // Vérifier si la cible est un joueur
            {
                int damages = Mathf.Min(GameRules.HitDamage, e.BonusPoints);
                e.TakeDamage(damages); // Infliger des dégâts au joueur
                AddPoints(damages); // Ajouter les points du joueur à soi-même
            }
    }

    private void StrikePunch()
    {
        if (weapon != Weapon.None || (nPlayer && !nPlayer.IsLocalPlayer))
            return;
        if (nPlayer != null) 
        { 
            nPlayer.SendPunch(); 
            return; 
        }

        Transform target = FindTargetInView(GameRules.PunchAngle, GameRules.PunchRange);
        if (target != null && target.TryGetComponent(out Entity e)) // Vérifier si la cible est un joueur
            e.TakeDamage(0);
    }

    private void PlayActionSound(string name)
    {
        if (nPlayer == null || nPlayer.IsLocalPlayer) GameMaster.PlayClip2D(name);
        else GameMaster.PlayClipAt(name, transform.position);
    }

    private IEnumerator PlaySoundAfter(float delay, string soundName)
    {
        yield return new WaitForSeconds(delay);
        PlayActionSound(soundName);
    }

    // Récepteurs des anciens événements d'animation (LaunchArrow, SwordAttack, Punch, PlaySound).
    // Conservés vides : les clips Hit/Punch/Shot/Slash les appellent encore. Le gameplay et les sons
    // sont désormais dans ActionTimeline ; ces événements peuvent être supprimés des clips sans autre changement.
    public void LaunchArrow() { }
    public void SwordAttack() { }
    public void Punch() { }
    public void PlaySound(string name) { }

    /// <summary>Effets d'une attaque (son puis dégâts ou tir) aux instants définis dans GameRules, indépendamment de l'animation.</summary>
    private IEnumerator ActionTimeline(Weapon attackWeapon)
    {
        float soundAt = 0f, impactAt;
        string sound = null;
        System.Action impact;
        switch (attackWeapon)
        {
            case Weapon.Sword:
                soundAt = GameRules.SlashSoundAt;
                sound = "Sword";
                impactAt = GameRules.SlashImpactAt;
                impact = StrikeSword;
                break;
            case Weapon.Bow:
                soundAt = impactAt = GameRules.ShotReleaseAt;
                sound = "Bow";
                impact = ReleaseArrow;
                break;
            default:
                impactAt = GameRules.PunchImpactAt;
                impact = StrikePunch;
                break;
        }

        if (sound != null)
        {
            yield return new WaitForSeconds(soundAt);
            PlayActionSound(sound);
        }
        yield return new WaitForSeconds(Mathf.Max(0f, impactAt - soundAt));
        impact();
        actionRoutine = null;
    }

    /// <summary>Joueurs distants : mêmes sons que pour le joueur local, déclenchés par le changement d'animation reçu (indices de AnimIds).</summary>
    public void PlayRemoteActionSounds(int animId)
    {
        switch (animId)
        {
            case 3: StartCoroutine(PlaySoundAfter(GameRules.HitSoundAt, "Hit")); break;        // Hit
            case 5: StartCoroutine(PlaySoundAfter(GameRules.SlashSoundAt, "Sword")); break;    // Slash
            case 6: StartCoroutine(PlaySoundAfter(GameRules.ShotReleaseAt, "Bow")); break;     // Shot
        }
    }

    public void TakeDamage(int damage)
    {
        AddPoints(-damage); // Soustraire les points en fonction des dégâts subis
        CancelAction(); // un coup reçu interrompt l'attaque en cours : ni dégâts, ni tir, ni son
        states["Hit"] = true;
        animator.speed = 1; // un coup reçu pendant un saut ne doit pas jouer l'animation à vitesse x4
        PlayAnimation(AnimIds.hashes[3]);
        RestartReset(GameRules.HitDuration);
        if (hitSoundRoutine != null)
            StopCoroutine(hitSoundRoutine);
        hitSoundRoutine = StartCoroutine(PlaySoundAfter(GameRules.HitSoundAt, "Hit"));
    }

    public virtual void AddPoints(int points)
    {
        if (nPlayer != null) return; // multijoueur : seul le serveur modifie les points
        BonusPoints = Mathf.Max(BonusPoints + points, 0);
    }

    public virtual void ApplyServerStats(int points, string weaponName, int mud, int spike)
    {
        BonusPoints = points;
        if (CurrentWeapon != weaponName) EquipWeapon(weaponName);
        trapQuantities["Mud"] = mud;
        trapQuantities["Spike"] = spike;
    }

    public virtual void ThrowTrap(string trapType)
    {
        if (nPlayer != null)   // multijoueur : le serveur vérifie le stock et renvoie les compteurs
        {
            if (trapQuantities.ContainsKey(trapType) && trapQuantities[trapType] > 0)
            {
                GameMaster.PlayClip2D(trapType);
                nPlayer.CmdSpawnObject(trapType);
            }
            return;
        }

        if (trapQuantities.ContainsKey(trapType) && trapQuantities[trapType] > 0)
        {
            GameObject trapPrefab = trapType == "Mud" ? MudPrefab : SpikePrefab;
            if (trapPrefab != null)
            {
                trapQuantities[trapType]--;
                GameMaster.PlayClip2D(trapType);

                Instantiate(trapPrefab, transform.position - transform.forward * GameRules.TrapDistanceBehind + Vector3.up * 0.1f, Quaternion.identity);
            }
        }
    }

    public virtual void AddTrap(string trapType)
    {
        if (trapQuantities.ContainsKey(trapType))
            trapQuantities[trapType]++;
    }

    private IEnumerator OnTriggerEnter(Collider other)
    {
        if (nPlayer != null && !nPlayer.IsLocalPlayer) yield break;

        if (other.gameObject.CompareTag("Mud"))
        {
            foreach (var state in states.Keys.ToList())
                states[state] = false; // Réinitialiser tous les états
            CancelAction(); // la boue interrompt l'attaque en cours
            states["Mud"] = true; // Activer l'état de boue
            animator.speed = 1; // Réinitialiser la vitesse de l'animation
            PlayAnimation(AnimIds.hashes[0]);
            yield return _waitForSeconds3; // Attendre 3 secondes pour simuler l'effet de la boue
            states["Mud"] = false; // Désactiver l'état de boue
            movementInput = Vector3.zero; // Arrêter le mouvement du joueur
            if (desiredInput != Vector2.zero)
                ApplyMove(desiredInput); // la direction est toujours demandée

            TrapAnimation(); // Démarrer l'animation de disparition du piège
        }
        else if (other.gameObject.CompareTag("Spike"))
        {
            states["Slow"] = true; // Activer l'état de ralentissement
            yield return _waitForSeconds3; // Attendre 3 secondes pour simuler l'effet de ralentissement
            states["Slow"] = false; // Désactiver l'état de ralentissement

            TrapAnimation(); // Démarrer l'animation de disparition du piège
        }

        void TrapAnimation()
        {
            if (other && other.TryGetComponent(out Animator anim))
            {
                anim.Play(TrapFadeOutHash); // Jouer l'animation de disparition du piège

                // Détruire l'objet bonus après application
                if (other)
                    if (nPlayer == null)
                        Destroy(other.gameObject, anim.GetCurrentAnimatorStateInfo(0).length);
                    else
                        nPlayer.CmdDestroyObject(other.gameObject, 0);
            }
        }
    }

    protected void InitMove(Vector2 input)
    {
        desiredInput = input;
        if (IsBusy)
            return;

        ApplyMove(input);
    }

    private void ApplyMove(Vector2 input)
    {
        bool bow = weapon == Weapon.Bow;
        movementInput = new(input.x, 0, input.y);
        states["Walk"] = bow;
        states["Run"] = !bow; // exclusifs : changer d'arme en courant ne laisse plus les deux à vrai
        PlayAnimation(AnimIds.hashes[bow ? 2 : 1]);
        animator.speed = 1;
    }

    protected void StopMove()
    {
        desiredInput = Vector2.zero;
        if (states["Mud"])
            return;

        movementInput = Vector3.zero;
        states["Walk"] = states["Run"] = false;
        if (IsBusy)
            return; // attaque ou coup reçu en cours : l'animation (et ses effets) va au bout, ResetAnimator rejouera Idle

        PlayAnimation(AnimIds.hashes[0]);
        animator.speed = 1;
    }

    public void Jump()
    {
        if (!CanActOnGround || states["Attack"] || states["Hit"] || states["Mud"])
            return;

        PlayAnimation(AnimIds.hashes[4]);
        animator.speed = 2f / jumpForce;
        verticalVelocity = Mathf.Sqrt(jumpForce * 2f * gravity) * speed;
        lastGroundedTime = -10f; // pas de double saut pendant le délai de grâce
        RestartReset(GameRules.JumpDuration);
    }

    public void Attack()
    {
        if (!CanActOnGround || states["Attack"] || states["Hit"] || states["Mud"])
            return;

        int attackAnimationId = weapon switch
        {
            Weapon.Sword => 5,
            Weapon.Bow => 6,
            _ => 7
        };
        PlayAnimation(AnimIds.hashes[attackAnimationId]);
        animator.speed = 1;
        states["Attack"] = true;

        CancelAction();
        float duration = weapon switch
        {
            Weapon.Sword => GameRules.SlashDuration,
            Weapon.Bow => GameRules.ShotDuration,
            _ => GameRules.PunchDuration
        };
        RestartReset(duration);
        actionRoutine = StartCoroutine(ActionTimeline(weapon));
    }

    public abstract string GetName();
}

enum Weapon
{
    None,
    Sword,
    Bow,
}
