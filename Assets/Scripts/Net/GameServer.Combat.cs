using System;
using System.Collections.Generic;

namespace TreasureNet
{
    /// <summary>
    /// Combat, flèches et pièges, côté serveur (J4b).
    ///
    /// Principe : le client dit seulement "j'attaque" / "je tire" / "je pose un piège".
    /// Le serveur décide de TOUT le reste à partir des positions qu'il a lui-même validées
    /// Limites assumées (à citer dans le rapport) :
    ///  - les positions du serveur ont quelques dizaines de ms de retard
    ///  - l'EFFET d'un piège (boue, ralentissement) est appliqué par le client touché
    /// </summary>
    public partial class GameServer
    {
        // Valeurs reprises du mode solo (Entity.FindTargetsInView / FindTargetInView / Arrow)
        private const float SwordRange = GameRules.SwordRange + GameRules.ServerRangeMargin;          // 2 m de rayon + épaisseur du joueur
        private const float SwordMinCos = GameRules.SwordMinCos;      // cos(50°) : demi-angle de 100°
        private const float PunchRange = GameRules.PunchRange + GameRules.ServerRangeMargin;
        private const float PunchMinCos = GameRules.PunchMinCos;      // cos(25°) : demi-angle de 50°
        private const float BowRange = GameRules.BowRange + GameRules.ServerRangeMargin;
        private const float BowMinCos = GameRules.BowMinCos;
        private const float MaxVerticalGap = 1.5f;      // on ne frappe pas quelqu'un à l'étage au-dessus
        private const int MeleeCooldownMs = GameRules.MeleeCooldownMs;
        private const int BowCooldownMs = GameRules.BowCooldownMs;
        private const int HitDamage = GameRules.HitDamage;

        private const float ArrowSpeed = GameRules.ArrowSpeed;
        private const int ArrowLifetimeMs = (int)(GameRules.ArrowLifetimeSec * 1000f);
        private const float ArrowHitRadius = 0.7f;      // rayon du joueur + de la flèche
        private const float PlayerHeight = 1.8f;
        private const float TrapDistanceBehind = GameRules.TrapDistanceBehind;  // le piège est posé derrière le joueur

        private class ServerArrow
        {
            public ushort Id;
            public byte Owner;
            public float X, Y, Z;
            public float Dx, Dy, Dz;
            public long SpawnMs, LastMs;
        }

        private readonly Dictionary<ushort, ServerArrow> arrows = new();
        private ushort nextArrowId = 1;

        // ------------------------------------------------------------ Géométrie

        /// <summary>Direction avant d'un joueur à partir de sa rotation (Unity : angle autour de l'axe Y).</summary>
        private static void Forward(float yawDegrees, out float fx, out float fz)
        {
            double rad = yawDegrees * Math.PI / 180.0;
            fx = (float)Math.Sin(rad);
            fz = (float)Math.Cos(rad);
        }

        private bool IsTargetable(RemotePlayer q) => q.Name != null && q.HasState && game.ContainsKey(q.Id);

        /// <summary>Distance horizontale et cosinus de l'angle entre l'avant de l'attaquant et la cible.</summary>
        private static bool InCone(RemotePlayer from, RemotePlayer to, float fx, float fz,
                                   float range, float minCos, out float cos)
        {
            cos = 0;
            float dx = to.X - from.X, dz = to.Z - from.Z;
            float dist = (float)Math.Sqrt(dx * dx + dz * dz);
            if (dist > range) return false;
            if (Math.Abs(to.Y - from.Y) > MaxVerticalGap) return false;
            if (dist < 0.001f) { cos = 1f; return true; } // exactement au même endroit
            cos = (dx * fx + dz * fz) / dist;
            return cos >= minCos;
        }

        // ------------------------------------------------------------ Épée et poing

        private void HandleAttack(RemotePlayer p, PlayerGameState s, byte kind)
        {
            if (!gameRunning || !p.HasState) return;
            long now = NetClock.NowMs;
            if (now < s.NextAttackMs) return; // trop rapide : ignoré (anti-spam)

            Forward(p.Yaw, out float fx, out float fz);
            bool scoreChanged = false;

            if (kind == AttackKind.Sword)
            {
                if (s.Weapon != WeaponId.Sword) return; // le client n'a pas d'épée : demande refusée
                s.NextAttackMs = now + MeleeCooldownMs;

                // L'épée touche TOUS les joueurs dans la zone
                foreach (RemotePlayer q in players.Values)
                    if (q != p && IsTargetable(q) && InCone(p, q, fx, fz, SwordRange, SwordMinCos, out _))
                        scoreChanged |= DealDamage(p.Id, s, q, HitDamage);
            }
            else if (kind == AttackKind.Punch)
            {
                if (s.Weapon != WeaponId.None) return;
                s.NextAttackMs = now + MeleeCooldownMs;

                // Le poing touche la cible la mieux alignée ; il ne vole rien mais étourdit (Damage = 0)
                RemotePlayer best = null;
                float bestCos = PunchMinCos;
                foreach (RemotePlayer q in players.Values)
                    if (q != p && IsTargetable(q) && InCone(p, q, fx, fz, PunchRange, PunchMinCos, out float cos) && cos >= bestCos)
                    {
                        best = q;
                        bestCos = cos;
                    }
                if (best != null) DealDamage(p.Id, s, best, 0);
            }

            if (scoreChanged) BroadcastStats();
        }

        /// <summary>
        /// Transfère jusqu'à "maxDamage" points de la cible vers l'attaquant et annonce le coup.
        /// "ownerState" peut être null (propriétaire de la flèche parti) : la cible perd alors ses points sans bénéficiaire.
        /// </summary>
        private bool DealDamage(byte ownerId, PlayerGameState ownerState, RemotePlayer target, int maxDamage)
        {
            if (!game.TryGetValue(target.Id, out PlayerGameState ts)) return false;

            int damage = Math.Min(maxDamage, ts.Points); // on ne peut pas voler plus que ce que la cible possède
            ts.Points -= damage;
            if (ownerState != null) ownerState.Points += damage;

            Broadcast(new HitMessage { Attacker = ownerId, Target = target.Id, Damage = (byte)damage });
            return damage > 0;
        }

        // ------------------------------------------------------------ Flèches

        private void HandleFireArrow(RemotePlayer p, PlayerGameState s)
        {
            if (!gameRunning || !p.HasState) return;
            if (s.Weapon != WeaponId.Bow) return;
            long now = NetClock.NowMs;
            if (now < s.NextAttackMs) return;
            s.NextAttackMs = now + BowCooldownMs;

            Forward(p.Yaw, out float fx, out float fz);

            // Visée automatique (comme en solo) : la cible la mieux alignée dans le cône
            RemotePlayer target = null;
            float bestCos = BowMinCos;
            foreach (RemotePlayer q in players.Values)
                if (q != p && IsTargetable(q) && InCone(p, q, fx, fz, BowRange, BowMinCos, out float cos) && cos >= bestCos)
                {
                    target = q;
                    bestCos = cos;
                }

            float dx, dy, dz;
            if (target != null)
            {
                dx = target.X - p.X;
                dy = target.Y + 0.5f - p.Y;
                dz = target.Z - p.Z;
                float len = (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (len < 0.001f) { dx = fx; dy = 0; dz = fz; }
                else { dx /= len; dy /= len; dz /= len; }
            }
            else
            {
                dx = fx; dy = 0; dz = fz; // pas de cible : tout droit devant
            }

            var arrow = new ServerArrow
            {
                Id = nextArrowId++,
                Owner = p.Id,
                X = p.X, Y = p.Y + 0.5f, Z = p.Z,
                Dx = dx, Dy = dy, Dz = dz,
                SpawnMs = now, LastMs = now,
            };
            arrows[arrow.Id] = arrow;

            Broadcast(new SpawnArrowMessage
            {
                ArrowId = arrow.Id, Owner = arrow.Owner,
                X = arrow.X, Y = arrow.Y, Z = arrow.Z,
                Dx = dx, Dy = dy, Dz = dz,
            });
        }

        /// <summary>Fait avancer toutes les flèches et détecte les touches (appelé à chaque frame par UpdateGame).</summary>
        private void UpdateArrows(long now)
        {
            if (arrows.Count == 0) return;

            List<ushort> finished = null;
            bool scoreChanged = false;

            foreach (ServerArrow a in arrows.Values)
            {
                float dt = (now - a.LastMs) / 1000f;
                a.LastMs = now;

                if (now - a.SpawnMs > ArrowLifetimeMs)
                {
                    finished ??= new();
                    finished.Add(a.Id);
                    continue;
                }

                // On teste la trajectoire parcourue depuis la dernière frame, par pas de 25 cm :
                // une flèche rapide ne "saute" pas par-dessus un joueur après un à-coup de framerate.
                float length = ArrowSpeed * dt;
                int steps = Math.Max(1, (int)Math.Ceiling(length / 0.25f));
                RemotePlayer hit = null;
                for (int i = 1; i <= steps && hit == null; i++)
                {
                    float t = length * i / steps;
                    float x = a.X + a.Dx * t, y = a.Y + a.Dy * t, z = a.Z + a.Dz * t;
                    foreach (RemotePlayer q in players.Values)
                    {
                        if (q.Id == a.Owner || !IsTargetable(q)) continue;
                        float ex = x - q.X, ez = z - q.Z;
                        if (ex * ex + ez * ez <= ArrowHitRadius * ArrowHitRadius && y >= q.Y - 0.1f && y <= q.Y + PlayerHeight)
                        {
                            hit = q;
                            break;
                        }
                    }
                }

                a.X += a.Dx * length; a.Y += a.Dy * length; a.Z += a.Dz * length;

                if (hit != null)
                {
                    game.TryGetValue(a.Owner, out PlayerGameState ownerState); // null si le tireur est parti
                    scoreChanged |= DealDamage(a.Owner, ownerState, hit, HitDamage);
                    finished ??= new();
                    finished.Add(a.Id);
                }
            }

            if (finished != null)
                foreach (ushort id in finished)
                {
                    arrows.Remove(id);
                    Broadcast(new RemoveArrowMessage { ArrowId = id });
                }
            if (scoreChanged) BroadcastStats();
        }

        // ------------------------------------------------------------ Pièges

        private void HandleThrowTrap(RemotePlayer p, PlayerGameState s, byte kind)
        {
            if (!gameRunning || !p.HasState) return;

            byte itemKind;
            if (kind == TrapKind.Mud)
            {
                if (s.Mud == 0) return; // plus de piège de ce type : demande refusée
                s.Mud--;
                itemKind = ItemKind.Mud;
            }
            else if (kind == TrapKind.Spike)
            {
                if (s.Spike == 0) return;
                s.Spike--;
                itemKind = ItemKind.Spike;
            }
            else return;

            // Le piège est posé derrière le joueur, à partir de SA position connue du serveur
            Forward(p.Yaw, out float fx, out float fz);
            var trap = new WorldItem
            {
                Id = nextItemId++,
                Kind = itemKind,
                X = p.X - fx * TrapDistanceBehind,
                Y = p.Y + 0.1f,
                Z = p.Z - fz * TrapDistanceBehind,
            };
            items[trap.Id] = trap;

            Broadcast(new SpawnItemMessage { ItemId = trap.Id, Kind = trap.Kind, X = trap.X, Y = trap.Y, Z = trap.Z });
            BroadcastStats(); // les compteurs de pièges ont changé
        }
    }
}
