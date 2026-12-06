using UnityEngine;

/// <summary>
/// Flèche du mode solo. En multijoueur, les flèches sont simulées par le serveur (voir ArrowVisual).
/// </summary>
public class Arrow : MonoBehaviour
{

    /// <summary>Point visé par la flèche.</summary>
    private Vector3 target;

    /// <summary>L'entité qui a tiré la flèche.</summary>
    private Entity Launcher;

    public void Initialize(Vector3 pos, Entity launcher)
    {
        target = pos;
        Launcher = launcher;
        enabled = true;
        Destroy(gameObject, GameRules.ArrowLifetimeSec);
    }

    private void Update() => transform.position = Vector3.MoveTowards(transform.position, target, GameRules.ArrowSpeed * Time.deltaTime);

    private void OnTriggerEnter(Collider other)
    {
        if (!enabled || other.gameObject == Launcher.gameObject)
            return; // Ignore le tireur

        if (other.gameObject.CompareTag("Terrain"))
            Destroy(gameObject);
        else if (other.gameObject.TryGetComponent(out Entity e))
        {
            int damages = Mathf.Min(GameRules.HitDamage, e.BonusPoints);
            e.TakeDamage(damages); // Infliger des dégâts à la cible
            Launcher.AddPoints(damages); // Le tireur récupère les points
            Destroy(gameObject);
        }
    }
}
