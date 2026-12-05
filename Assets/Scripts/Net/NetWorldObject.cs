using UnityEngine;

/// <summary>
/// Identifiant serveur d'un objet du monde créé sur ordre du serveur (piège posé par un joueur).
/// Permet de retrouver l'identifiant quand le jeu doit parler de cet objet au serveur.
/// </summary>
public class NetWorldObject : MonoBehaviour
{
    public ushort Id;
}
