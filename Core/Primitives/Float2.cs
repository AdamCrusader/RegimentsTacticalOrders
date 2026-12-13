using System;

namespace RegimentsTacticalOrders
{
    /// <summary>
    /// Pure-C# 2D ground-plane vector primitive (X, Z) shared across headless algorithms and unit tests
    /// without requiring UnityEngine runtime types.
    /// </summary>
    internal readonly struct Float2 : IEquatable<Float2>
    {
        public static readonly Float2 Zero = new Float2(0f, 0f);

        public readonly float X;
        public readonly float Z;

        public Float2(float x, float z)
        {
            X = x;
            Z = z;
        }

        public float LengthSq => X * X + Z * Z;

        public float Length => (float)Math.Sqrt(X * X + Z * Z);

        public Float2 Normalized()
        {
            float lenSq = LengthSq;
            if (lenSq <= 1e-12f)
                return Zero;
            float invLen = 1f / (float)Math.Sqrt(lenSq);
            return new Float2(X * invLen, Z * invLen);
        }

        public Float2 RotateRad(float radians)
        {
            float c = (float)Math.Cos(radians);
            float s = (float)Math.Sin(radians);
            return new Float2(X * c - Z * s, X * s + Z * c);
        }

        public static float Distance(Float2 a, Float2 b) => (a - b).Length;

        public static float DistanceSq(Float2 a, Float2 b) => (a - b).LengthSq;

        public static float Dot(Float2 a, Float2 b) => a.X * b.X + a.Z * b.Z;

        public static Float2 operator +(Float2 a, Float2 b) => new Float2(a.X + b.X, a.Z + b.Z);

        public static Float2 operator -(Float2 a, Float2 b) => new Float2(a.X - b.X, a.Z - b.Z);

        public static Float2 operator -(Float2 a) => new Float2(-a.X, -a.Z);

        public static Float2 operator *(Float2 a, float scalar) => new Float2(a.X * scalar, a.Z * scalar);

        public static Float2 operator *(float scalar, Float2 a) => new Float2(a.X * scalar, a.Z * scalar);

        public static Float2 operator /(Float2 a, float scalar) => new Float2(a.X / scalar, a.Z / scalar);

        public static bool operator ==(Float2 left, Float2 right) => left.Equals(right);

        public static bool operator !=(Float2 left, Float2 right) => !left.Equals(right);

        public bool Equals(Float2 other) => X.Equals(other.X) && Z.Equals(other.Z);

        public override bool Equals(object obj) => obj is Float2 other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (X.GetHashCode() * 397) ^ Z.GetHashCode();
            }
        }

        public override string ToString() => $"({X:0.###}, {Z:0.###})";
    }
}
