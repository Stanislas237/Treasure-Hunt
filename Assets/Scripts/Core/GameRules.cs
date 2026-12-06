/// <summary>
/// Règles du jeu partagées par le solo (Entity, GameManager, Coin, Treasure...) et le serveur (GameServer).
/// Source unique : modifier une valeur ici la modifie des deux côtés. Aucune dépendance à Unity.
/// </summary>
public static class GameRules
{
    // ---------------------------------------------------------------- Manche
    public const int MatchDurationSec = 181;
    public const float FirstSpawnDelaySec = 3f;
    public const float SpawnIntervalSec = 15f;

    // ---------------------------------------------------------------- Arène (ellipse jouable)
    public const float ArenaCenterX = 3.7f;
    public const float ArenaCenterZ = 0f;
    public const float ArenaRadiusX = 9f;
    public const float ArenaRadiusZ = 8.8f;
    public const float RespawnHeight = 5f;
    public const float FallY = -20f;            // sous ce niveau, le joueur est tombé (solo : réapparition)

    // ---------------------------------------------------------------- Points
    public const int CoinPoints = 10;
    public const int TreasurePoints = 40;
    public const int FallPenalty = 5;
    public const int HitDamage = 5;

    // ---------------------------------------------------------------- Déplacement
    public const float MoveSpeed = 4f;
    public const float TrapDistanceBehind = 1.5f;

    // ---------------------------------------------------------------- Combat (mètres / degrés d'ouverture totale)
    public const float SwordRange = 2f;
    public const float SwordAngle = 100f;
    public const float PunchRange = 2f / 3f;    // portée du poing divisée par 3 (0,67 m)
    public const float PunchAngle = 50f;
    public const float BowRange = 10f;
    public const float BowAngle = 50f;

    // Le serveur est plus tolérant (latence, épaisseur du joueur) et compare des cosinus
    public const float ServerRangeMargin = 0.5f;
    public const float SwordMinCos = 0.6428f;   // cos(SwordAngle / 2)
    public const float PunchMinCos = 0.9063f;   // cos(PunchAngle / 2)
    public const float BowMinCos = 0.9063f;     // cos(BowAngle / 2)
    public const int MeleeCooldownMs = 400;     // anti-spam serveur
    public const int BowCooldownMs = 600;

    public const float ArrowSpeed = 20f;
    public const float ArrowLifetimeSec = 5f;

    // ---------------------------------------------------------------- Timeline des actions
    // Secondes depuis le début de l'action. Reprises des clips d'animation d'origine :
    // le gameplay ne dépend plus de leurs événements ni de leur durée.
    public const float SlashDuration = 2.43f;
    public const float SlashSoundAt = 1.33f;
    public const float SlashImpactAt = 1.53f;
    public const float ShotDuration = 0.63f;
    public const float ShotReleaseAt = 0.57f;   // son et départ de la flèche
    public const float PunchDuration = 1.10f;
    public const float PunchImpactAt = 0.80f;
    public const float HitDuration = 1.37f;
    public const float HitSoundAt = 0.20f;
    public const float JumpDuration = 0.65f;

    // ---------------------------------------------------------------- Apparitions
    /// <summary>Tirage entier 0..9 : 8 ou 9 donne un trésor (20 %), sinon une pièce.</summary>
    public static bool IsTreasureRoll(int roll0to9) => roll0to9 > 7;

    /// <summary>Contenu d'un trésor pour un tirage entre 0 et 1.</summary>
    public static ChestReward RollChest(double roll)
    {
        if (roll < 0.10) return ChestReward.Nothing;   // 10 %
        if (roll < 0.45) return ChestReward.Sword;     // 35 %
        if (roll < 0.80) return ChestReward.Bow;       // 35 %
        if (roll < 0.90) return ChestReward.Spike;     // 10 %
        return ChestReward.Mud;                        // 10 %
    }
}

public enum ChestReward
{
    Nothing,
    Sword,
    Bow,
    Spike,
    Mud,
}
