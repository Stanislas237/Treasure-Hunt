using UnityEngine;

public class Treasure : SpawnableBonus
{
    protected override void ApplyBonus(Entity e)
    {
        if (e is Player p && e.enabled)
            GameMaster.PlayClip2D("Treasure");
            
        e.AddPoints(GameRules.TreasurePoints); // Add points to the entity

        switch (GameRules.RollChest(Random.Range(0f, 1f)))
        {
            case ChestReward.Sword: e.EquipWeapon("Sword"); break;
            case ChestReward.Bow: e.EquipWeapon("Bow"); break;
            case ChestReward.Spike: e.AddTrap("Spike"); break;
            case ChestReward.Mud: e.AddTrap("Mud"); break;
        }
    }
}