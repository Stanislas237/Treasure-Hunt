using System;

namespace TreasureNet
{
    /// <summary>
    /// Quantification : représenter un nombre à virgule (float, 4 octets) par un entier plus petit
    /// en acceptant une petite perte de précision. C'est la technique de base pour réduire la taille
    /// des paquets d'un jeu en réseau.
    ///
    ///   Position : un float (4 octets) devient un entier 16 bits (2 octets), au centimètre près.
    ///              Étendue : de -327,68 m à +327,67 m, largement assez pour notre arène (±100 m).
    ///   Rotation : un float (4 octets) devient 1 octet : 256 pas de 1,4 degré.
    ///
    /// Une position (x, y, z) passe de 12 à 6 octets, la rotation de 4 à 1 octet.
    /// </summary>
    public static class Quant
    {
        private const float PositionScale = 100f; // 1 unité entière = 1 cm

        public static short PositionToShort(float meters)
        {
            double scaled = Math.Round(meters * PositionScale);
            if (double.IsNaN(scaled)) return 0;
            return (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, scaled)); // saturation, pas de débordement
        }

        public static float ShortToPosition(short value) => value / PositionScale;

        public static byte YawToByte(float degrees)
        {
            float normalized = degrees % 360f;
            if (normalized < 0f) normalized += 360f;
            return (byte)((int)Math.Round(normalized / 360f * 256f) & 0xFF); // 256 -> 0 : tour complet
        }

        public static float ByteToYaw(byte value) => value * 360f / 256f;
    }
}
