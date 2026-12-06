using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;

public class Player : Entity
{
#if UNITY_ANDROID || UNITY_IOS
    /// <summary>
    /// Input system for Mobile actions.
    /// </summary>
    private JoyStick joyStick;

#else
    /// <summary>
    /// Input system for PC actions.
    /// </summary>
    private PlayerInputActions inputActions;

    private void OnEnable() => inputActions?.Player.Enable();

    private void OnDisable() => inputActions?.Player.Disable();

    private void OnMovePerformed(InputAction.CallbackContext ctx) => InitMove(ctx.ReadValue<Vector2>());
    private void OnMoveCanceled(InputAction.CallbackContext ctx) => StopMove();
    private void OnJumpPerformed(InputAction.CallbackContext ctx) => Jump();
    private void OnAttackPerformed(InputAction.CallbackContext ctx) => TryAttack();

    private void OnInteractPerformed(InputAction.CallbackContext ctx)
    {
        if (trapQuantities["Mud"] > 0) ThrowTrap("Mud");
        else ThrowTrap("Spike");
    }

    // Désabonnement et libération des actions (sinon les callbacks survivent à la scène)
    private void OnDestroy()
    {
        if (inputActions == null)
            return;

        inputActions.Player.Move.performed -= OnMovePerformed;
        inputActions.Player.Move.canceled -= OnMoveCanceled;
        inputActions.Player.Jump.performed -= OnJumpPerformed;
        inputActions.Player.Attack.performed -= OnAttackPerformed;
        inputActions.Player.Interact.performed -= OnInteractPerformed;
        inputActions.Dispose();
        inputActions = null;
    }
#endif

    /// <summary>
    /// UI component to display player points.
    /// </summary>
    PlayerUI playerUI;

    protected override bool Start()
    {
        // Getting Player UI
        playerUI = GetComponent<PlayerUI>();

        // Parent's Start method
        if (!base.Start())
            return false;

        // Initialize input actions
#if UNITY_ANDROID || UNITY_IOS
        joyStick = FindFirstObjectByType<JoyStick>(FindObjectsInactive.Include);

        joyStick.OnMove = vector =>
        {
            if (vector == Vector2.zero)
                StopMove();
            else
                InitMove(vector);
        };
#else
        inputActions = new();
        inputActions.Player.Enable();

        inputActions.Player.Move.performed += OnMovePerformed;
        inputActions.Player.Move.canceled += OnMoveCanceled;
        inputActions.Player.Jump.performed += OnJumpPerformed;
        inputActions.Player.Attack.performed += OnAttackPerformed;
        inputActions.Player.Interact.performed += OnInteractPerformed;
#endif
        return true;
    }

#if UNITY_ANDROID || UNITY_IOS
    private void OnDestroy()
    {
        if (joyStick != null)
            joyStick.OnMove = null;
    }
#endif

    /// <summary>
    /// Attaque et fige le déplacement pendant l'action (pas de glissade). Si la direction est toujours maintenue,
    /// le déplacement reprend à la fin de l'attaque. Utilisée par le clavier/manette et par le bouton mobile.
    /// </summary>
    public void TryAttack()
    {
        bool wasBusy = IsBusy;
        Attack();
        if (!wasBusy && IsBusy)
            movementInput = Vector3.zero;
    }

    public override void EquipWeapon(string newWeapon)
    {
        base.EquipWeapon(newWeapon);
        playerUI.UpdateWeaponIcon(newWeapon); // Mettre à jour l'icône de l'arme dans l'interface utilisateur
        nPlayer?.CmdSetWeapon(newWeapon);
    }

    public override void ApplyServerStats(int points, string weaponName, int mud, int spike)
    {
        base.ApplyServerStats(points, weaponName, mud, spike);
        playerUI.UpdatePoints(BonusPoints);
        if (nPlayer == null || nPlayer.IsLocalPlayer) // les compteurs de pièges ne concernent que notre HUD
            playerUI.UpdateTrapCounts(trapQuantities["Mud"], trapQuantities["Spike"]);
    }

    public override void AddPoints(int points)
    {
        base.AddPoints(points);
        playerUI.UpdatePoints(BonusPoints); // Mettre à jour l'interface utilisateur avec les nouveaux points
        nPlayer?.CmdSetPoints(BonusPoints);
    }

    public override void ThrowTrap(string trapType)
    {
        base.ThrowTrap(trapType);
        playerUI.UpdateTrapCounts(trapQuantities["Mud"], trapQuantities["Spike"]); // Mettre à jour les compteurs de pièges dans l'interface utilisateur
    }

    public override void AddTrap(string trapType)
    {
        base.AddTrap(trapType);
        playerUI.UpdateTrapCounts(trapQuantities["Mud"], trapQuantities["Spike"]); // Mettre à jour les compteurs de pièges dans l'interface utilisateur
    }

    public override string GetName()
    {
        if (nPlayer == null)
            return GameManager.PlayerName;
        else
            return nPlayer.playerName;
    }
}
