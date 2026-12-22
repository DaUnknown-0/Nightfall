// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * Unity's small value types and Mathf, computed in plain .NET.
 *
 * In an Il2CppInterop build every constructor, operator and property of UnityEngine.Vector2, Vector3, Color,
 * Quaternion, Bounds and Rect, and every call into UnityEngine.Mathf, is a call through il2cpp_runtime_invoke. Each one
 * that returns a value also leaves a box on the Il2Cpp heap. Only the raw fields are free.
 *
 * A type of this namespace wins over the one from "using UnityEngine", so all code of this mod uses the types below
 * without having to change. They have the same memory layout and the same formulas as Unity's and convert both ways
 * without a call, so they can be passed to and taken from the engine directly.
 *
 * Three rules when writing code here:
 *   - "var p = transform.position" gives Unity's own type and every calculation with p crosses over again.
 *     Write "Vector3 p = transform.position".
 *   - Harmony patch parameters, typeof(...) in patch attributes, Il2Cpp arrays and values that other mods read as
 *     object need the real type: write UnityEngine.Vector3 there.
 *   - Methods of classes that are registered in Il2Cpp need [HideFromIl2Cpp] when these types are in their signature.
 */
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using U = UnityEngine;

namespace Nightfall
{
    internal static class UnityExtensions
    {
        /// <summary>The managed array as an Il2Cpp array of the engine's own type (same layout): one block copy.</summary>
        public static unsafe Il2CppStructArray<U.Vector3> ToIl2Cpp(this Vector3[] a)
        {
            if (a == null) return null;
            var d = new Il2CppStructArray<U.Vector3>(a.LongLength);
            fixed (Vector3* p = a) Fill(d.Pointer, p, a.LongLength * sizeof(Vector3));
            return d;
        }
        public static unsafe Il2CppStructArray<U.Vector2> ToIl2Cpp(this Vector2[] a)
        {
            if (a == null) return null;
            var d = new Il2CppStructArray<U.Vector2>(a.LongLength);
            fixed (Vector2* p = a) Fill(d.Pointer, p, a.LongLength * sizeof(Vector2));
            return d;
        }
        public static unsafe Il2CppStructArray<U.Color> ToIl2Cpp(this Color[] a)
        {
            if (a == null) return null;
            var d = new Il2CppStructArray<U.Color>(a.LongLength);
            fixed (Color* p = a) Fill(d.Pointer, p, a.LongLength * sizeof(Color));
            return d;
        }
        public static unsafe Il2CppStructArray<int> ToIl2Cpp(this int[] a)
        {
            if (a == null) return null;
            var d = new Il2CppStructArray<int>(a.LongLength);
            fixed (int* p = a) Fill(d.Pointer, p, a.LongLength * sizeof(int));
            return d;
        }
        /// <summary>Element 0 of an Il2Cpp array lies behind its header of four pointers.</summary>
        private static unsafe void Fill(IntPtr array, void* src, long bytes)
        {
            if (bytes > 0) Buffer.MemoryCopy(src, (void*)IntPtr.Add(array, 4 * IntPtr.Size), bytes, bytes);
        }
    }

    internal static class Mathf
    {
        public const float PI = (float)Math.PI;
        public const float Deg2Rad = (float)Math.PI / 180f;
        public const float Rad2Deg = 57.29578f;
        public const float Infinity = float.PositiveInfinity;
        public const float NegativeInfinity = float.NegativeInfinity;
        public const float Epsilon = float.Epsilon;

        internal const MethodImplOptions Inline = MethodImplOptions.AggressiveInlining;

        public static float Sin(float f) => (float)Math.Sin(f);
        public static float Cos(float f) => (float)Math.Cos(f);
        public static float Tan(float f) => (float)Math.Tan(f);
        public static float Asin(float f) => (float)Math.Asin(f);
        public static float Acos(float f) => (float)Math.Acos(f);
        public static float Atan(float f) => (float)Math.Atan(f);
        public static float Atan2(float y, float x) => (float)Math.Atan2(y, x);
        [MethodImpl(Inline)] public static float Sqrt(float f) => (float)Math.Sqrt(f);
        public static float Pow(float f, float p) => (float)Math.Pow(f, p);
        public static float Exp(float p) => (float)Math.Exp(p);
        public static float Log(float f) => (float)Math.Log(f);
        public static float Log(float f, float p) => (float)Math.Log(f, p);
        public static float Log10(float f) => (float)Math.Log10(f);
        [MethodImpl(Inline)] public static float Ceil(float f) => (float)Math.Ceiling(f);
        [MethodImpl(Inline)] public static float Floor(float f) => (float)Math.Floor(f);
        [MethodImpl(Inline)] public static float Round(float f) => (float)Math.Round(f);
        [MethodImpl(Inline)] public static int CeilToInt(float f) => (int)Math.Ceiling(f);
        [MethodImpl(Inline)] public static int FloorToInt(float f) => (int)Math.Floor(f);
        [MethodImpl(Inline)] public static int RoundToInt(float f) => (int)Math.Round(f);

        [MethodImpl(Inline)] public static float Abs(float f) => Math.Abs(f);
        [MethodImpl(Inline)] public static int Abs(int v) => Math.Abs(v);
        [MethodImpl(Inline)] public static float Min(float a, float b) => a < b ? a : b;
        [MethodImpl(Inline)] public static float Min(float a, float b, float c) => Min(Min(a, b), c);
        [MethodImpl(Inline)] public static float Min(float a, float b, float c, float d) => Min(Min(Min(a, b), c), d);
        [MethodImpl(Inline)] public static int Min(int a, int b) => a < b ? a : b;
        [MethodImpl(Inline)] public static int Min(int a, int b, int c) => Min(Min(a, b), c);
        [MethodImpl(Inline)] public static float Max(float a, float b) => a > b ? a : b;
        [MethodImpl(Inline)] public static float Max(float a, float b, float c) => Max(Max(a, b), c);
        [MethodImpl(Inline)] public static float Max(float a, float b, float c, float d) => Max(Max(Max(a, b), c), d);
        [MethodImpl(Inline)] public static int Max(int a, int b) => a > b ? a : b;
        [MethodImpl(Inline)] public static int Max(int a, int b, int c) => Max(Max(a, b), c);
        [MethodImpl(Inline)] public static float Sign(float f) => f >= 0f ? 1f : -1f;
        [MethodImpl(Inline)] public static float Clamp(float v, float min, float max) => v < min ? min : v > max ? max : v;
        [MethodImpl(Inline)] public static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
        [MethodImpl(Inline)] public static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        [MethodImpl(Inline)] public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        [MethodImpl(Inline)] public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
        public static float InverseLerp(float a, float b, float v) => a != b ? Clamp01((v - a) / (b - a)) : 0f;

        public static float SmoothStep(float from, float to, float t)
        {
            t = Clamp01(t);
            t = -2f * t * t * t + 3f * t * t;
            return to * t + from * (1f - t);
        }

        public static float Repeat(float t, float length) => Clamp(t - Floor(t / length) * length, 0f, length);

        public static float PingPong(float t, float length)
        {
            t = Repeat(t, length * 2f);
            return length - Abs(t - length);
        }

        public static float DeltaAngle(float current, float target)
        {
            float d = Repeat(target - current, 360f);
            return d > 180f ? d - 360f : d;
        }

        public static float LerpAngle(float a, float b, float t) => a + DeltaAngle(a, b) * Clamp01(t);

        public static float MoveTowards(float current, float target, float maxDelta) =>
            Abs(target - current) <= maxDelta ? target : current + Sign(target - current) * maxDelta;

        public static bool Approximately(float a, float b) =>
            Abs(b - a) < Max(1e-6f * Max(Abs(a), Abs(b)), Epsilon * 8f);

        /// <summary>Lives in the engine, there is no managed formula for it.</summary>
        public static float PerlinNoise(float x, float y) => U.Mathf.PerlinNoise(x, y);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Vector2 : IEquatable<Vector2>
    {
        public float x, y;

        [MethodImpl(Mathf.Inline)] public Vector2(float x, float y) { this.x = x; this.y = y; }

        public static Vector2 zero => default;
        public static Vector2 one => new Vector2(1f, 1f);
        public static Vector2 up => new Vector2(0f, 1f);
        public static Vector2 down => new Vector2(0f, -1f);
        public static Vector2 left => new Vector2(-1f, 0f);
        public static Vector2 right => new Vector2(1f, 0f);

        public float sqrMagnitude { [MethodImpl(Mathf.Inline)] get => x * x + y * y; }
        public float magnitude { [MethodImpl(Mathf.Inline)] get => Mathf.Sqrt(x * x + y * y); }
        public Vector2 normalized { get { float m = magnitude; return m > 1e-5f ? new Vector2(x / m, y / m) : default; } }
        public void Normalize() => this = normalized;
        public void Set(float newX, float newY) { x = newX; y = newY; }

        [MethodImpl(Mathf.Inline)] public static float Dot(Vector2 a, Vector2 b) => a.x * b.x + a.y * b.y;
        [MethodImpl(Mathf.Inline)]
        public static float Distance(Vector2 a, Vector2 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y;
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
        public static Vector2 Lerp(Vector2 a, Vector2 b, float t)
        {
            t = Mathf.Clamp01(t);
            return new Vector2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
        }
        public static Vector2 LerpUnclamped(Vector2 a, Vector2 b, float t) => new Vector2(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t);
        public static Vector2 Min(Vector2 a, Vector2 b) => new Vector2(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y));
        public static Vector2 Max(Vector2 a, Vector2 b) => new Vector2(Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        public static Vector2 Scale(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        public static Vector2 Perpendicular(Vector2 d) => new Vector2(-d.y, d.x);
        public static float Angle(Vector2 from, Vector2 to)
        {
            float d = Mathf.Sqrt(from.sqrMagnitude * to.sqrMagnitude);
            return d < 1e-15f ? 0f : Mathf.Acos(Mathf.Clamp(Dot(from, to) / d, -1f, 1f)) * Mathf.Rad2Deg;
        }
        public static float SignedAngle(Vector2 from, Vector2 to) => Angle(from, to) * Mathf.Sign(from.x * to.y - from.y * to.x);
        public static Vector2 ClampMagnitude(Vector2 v, float max)
        {
            float sq = v.sqrMagnitude;
            if (sq <= max * max) return v;
            float m = Mathf.Sqrt(sq);
            return new Vector2(v.x / m * max, v.y / m * max);
        }
        public static Vector2 MoveTowards(Vector2 current, Vector2 target, float maxDelta)
        {
            float dx = target.x - current.x, dy = target.y - current.y, sq = dx * dx + dy * dy;
            if (sq == 0f || (maxDelta >= 0f && sq <= maxDelta * maxDelta)) return target;
            float d = Mathf.Sqrt(sq);
            return new Vector2(current.x + dx / d * maxDelta, current.y + dy / d * maxDelta);
        }

        [MethodImpl(Mathf.Inline)] public static Vector2 operator +(Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator +(Vector2 a, U.Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator +(U.Vector2 a, Vector2 b) => new Vector2(a.x + b.x, a.y + b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator -(Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator -(Vector2 a, U.Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator -(U.Vector2 a, Vector2 b) => new Vector2(a.x - b.x, a.y - b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator *(Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator *(Vector2 a, U.Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator *(U.Vector2 a, Vector2 b) => new Vector2(a.x * b.x, a.y * b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator /(Vector2 a, Vector2 b) => new Vector2(a.x / b.x, a.y / b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator /(Vector2 a, U.Vector2 b) => new Vector2(a.x / b.x, a.y / b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator /(U.Vector2 a, Vector2 b) => new Vector2(a.x / b.x, a.y / b.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator -(Vector2 a) => new Vector2(-a.x, -a.y);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator *(Vector2 a, float d) => new Vector2(a.x * d, a.y * d);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator *(float d, Vector2 a) => new Vector2(a.x * d, a.y * d);
        [MethodImpl(Mathf.Inline)] public static Vector2 operator /(Vector2 a, float d) => new Vector2(a.x / d, a.y / d);
        public static bool operator ==(Vector2 a, Vector2 b) { float dx = a.x - b.x, dy = a.y - b.y; return dx * dx + dy * dy < 9.99999944E-11f; }
        public static bool operator !=(Vector2 a, Vector2 b) => !(a == b);
        public static bool operator ==(Vector2 a, U.Vector2 b) { float dx = a.x - b.x, dy = a.y - b.y; return dx * dx + dy * dy < 9.99999944E-11f; }
        public static bool operator !=(Vector2 a, U.Vector2 b) => !(a == b);
        public static bool operator ==(U.Vector2 a, Vector2 b) { float dx = a.x - b.x, dy = a.y - b.y; return dx * dx + dy * dy < 9.99999944E-11f; }
        public static bool operator !=(U.Vector2 a, Vector2 b) => !(a == b);

        [MethodImpl(Mathf.Inline)] public static implicit operator U.Vector2(Vector2 v) => new U.Vector2 { x = v.x, y = v.y };
        [MethodImpl(Mathf.Inline)] public static implicit operator Vector2(U.Vector2 v) => new Vector2(v.x, v.y);
        [MethodImpl(Mathf.Inline)] public static implicit operator Vector2(U.Vector3 v) => new Vector2(v.x, v.y);
        [MethodImpl(Mathf.Inline)] public static implicit operator Vector2(Vector3 v) => new Vector2(v.x, v.y);
        [MethodImpl(Mathf.Inline)] public static implicit operator Vector3(Vector2 v) => new Vector3(v.x, v.y, 0f);
        [MethodImpl(Mathf.Inline)] public static implicit operator U.Vector3(Vector2 v) => new U.Vector3 { x = v.x, y = v.y };

        public bool Equals(Vector2 o) => x == o.x && y == o.y;
        public override bool Equals(object o) => o is Vector2 v && Equals(v);
        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2);
        public override string ToString() => ((U.Vector2)this).ToString();
        public string ToString(string format) => ((U.Vector2)this).ToString(format);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Vector3 : IEquatable<Vector3>
    {
        public float x, y, z;

        [MethodImpl(Mathf.Inline)] public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        [MethodImpl(Mathf.Inline)] public Vector3(float x, float y) { this.x = x; this.y = y; z = 0f; }

        public static Vector3 zero => default;
        public static Vector3 one => new Vector3(1f, 1f, 1f);
        public static Vector3 up => new Vector3(0f, 1f, 0f);
        public static Vector3 down => new Vector3(0f, -1f, 0f);
        public static Vector3 left => new Vector3(-1f, 0f, 0f);
        public static Vector3 right => new Vector3(1f, 0f, 0f);
        public static Vector3 forward => new Vector3(0f, 0f, 1f);
        public static Vector3 back => new Vector3(0f, 0f, -1f);

        public float this[int i]
        {
            get => i == 0 ? x : i == 1 ? y : i == 2 ? z : throw new IndexOutOfRangeException();
            set { if (i == 0) x = value; else if (i == 1) y = value; else if (i == 2) z = value; else throw new IndexOutOfRangeException(); }
        }

        public float sqrMagnitude { [MethodImpl(Mathf.Inline)] get => x * x + y * y + z * z; }
        public float magnitude { [MethodImpl(Mathf.Inline)] get => Mathf.Sqrt(x * x + y * y + z * z); }
        public Vector3 normalized { get { float m = magnitude; return m > 1e-5f ? new Vector3(x / m, y / m, z / m) : default; } }
        public void Normalize() => this = normalized;
        public static Vector3 Normalize(Vector3 v) => v.normalized;
        public void Set(float newX, float newY, float newZ) { x = newX; y = newY; z = newZ; }

        [MethodImpl(Mathf.Inline)] public static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;
        public static Vector3 Cross(Vector3 a, Vector3 b) => new Vector3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        [MethodImpl(Mathf.Inline)]
        public static float Distance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        public static Vector3 Lerp(Vector3 a, Vector3 b, float t) => LerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Vector3 LerpUnclamped(Vector3 a, Vector3 b, float t) =>
            new Vector3(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t);
        public static Vector3 Min(Vector3 a, Vector3 b) => new Vector3(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Min(a.z, b.z));
        public static Vector3 Max(Vector3 a, Vector3 b) => new Vector3(Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y), Mathf.Max(a.z, b.z));
        public static Vector3 Scale(Vector3 a, Vector3 b) => new Vector3(a.x * b.x, a.y * b.y, a.z * b.z);
        public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDelta)
        {
            float dx = target.x - current.x, dy = target.y - current.y, dz = target.z - current.z, sq = dx * dx + dy * dy + dz * dz;
            if (sq == 0f || (maxDelta >= 0f && sq <= maxDelta * maxDelta)) return target;
            float d = Mathf.Sqrt(sq);
            return new Vector3(current.x + dx / d * maxDelta, current.y + dy / d * maxDelta, current.z + dz / d * maxDelta);
        }

        [MethodImpl(Mathf.Inline)] public static Vector3 operator +(Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator +(Vector3 a, U.Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator +(U.Vector3 a, Vector3 b) => new Vector3(a.x + b.x, a.y + b.y, a.z + b.z);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator -(Vector3 a, U.Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator -(U.Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator -(Vector3 a) => new Vector3(-a.x, -a.y, -a.z);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator *(Vector3 a, float d) => new Vector3(a.x * d, a.y * d, a.z * d);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator *(float d, Vector3 a) => new Vector3(a.x * d, a.y * d, a.z * d);
        [MethodImpl(Mathf.Inline)] public static Vector3 operator /(Vector3 a, float d) => new Vector3(a.x / d, a.y / d, a.z / d);
        public static bool operator ==(Vector3 a, Vector3 b) { float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z; return dx * dx + dy * dy + dz * dz < 9.99999944E-11f; }
        public static bool operator !=(Vector3 a, Vector3 b) => !(a == b);
        public static bool operator ==(Vector3 a, U.Vector3 b) { float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z; return dx * dx + dy * dy + dz * dz < 9.99999944E-11f; }
        public static bool operator !=(Vector3 a, U.Vector3 b) => !(a == b);
        public static bool operator ==(U.Vector3 a, Vector3 b) { float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z; return dx * dx + dy * dy + dz * dz < 9.99999944E-11f; }
        public static bool operator !=(U.Vector3 a, Vector3 b) => !(a == b);

        [MethodImpl(Mathf.Inline)] public static implicit operator U.Vector3(Vector3 v) => new U.Vector3 { x = v.x, y = v.y, z = v.z };
        [MethodImpl(Mathf.Inline)] public static implicit operator Vector3(U.Vector3 v) => new Vector3(v.x, v.y, v.z);
        [MethodImpl(Mathf.Inline)] public static implicit operator Vector3(U.Vector2 v) => new Vector3(v.x, v.y, 0f);
        [MethodImpl(Mathf.Inline)] public static implicit operator U.Vector2(Vector3 v) => new U.Vector2 { x = v.x, y = v.y };

        public bool Equals(Vector3 o) => x == o.x && y == o.y && z == o.z;
        public override bool Equals(object o) => o is Vector3 v && Equals(v);
        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2);
        public override string ToString() => ((U.Vector3)this).ToString();
        public string ToString(string format) => ((U.Vector3)this).ToString(format);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Color : IEquatable<Color>
    {
        public float r, g, b, a;

        [MethodImpl(Mathf.Inline)] public Color(float r, float g, float b, float a) { this.r = r; this.g = g; this.b = b; this.a = a; }
        [MethodImpl(Mathf.Inline)] public Color(float r, float g, float b) { this.r = r; this.g = g; this.b = b; a = 1f; }

        public static Color white => new Color(1f, 1f, 1f, 1f);
        public static Color black => new Color(0f, 0f, 0f, 1f);
        public static Color clear => default;
        public static Color red => new Color(1f, 0f, 0f, 1f);
        public static Color green => new Color(0f, 1f, 0f, 1f);
        public static Color blue => new Color(0f, 0f, 1f, 1f);
        public static Color yellow => new Color(1f, 0.92156863f, 0.015686275f, 1f);
        public static Color cyan => new Color(0f, 1f, 1f, 1f);
        public static Color magenta => new Color(1f, 0f, 1f, 1f);
        public static Color gray => new Color(0.5f, 0.5f, 0.5f, 1f);
        public static Color grey => gray;

        public float grayscale => 0.299f * r + 0.587f * g + 0.114f * b;
        public float maxColorComponent => Mathf.Max(Mathf.Max(r, g), b);

        public static Color Lerp(Color a, Color b, float t) => LerpUnclamped(a, b, Mathf.Clamp01(t));
        public static Color LerpUnclamped(Color a, Color b, float t) =>
            new Color(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);
        public static Color HSVToRGB(float h, float s, float v) => U.Color.HSVToRGB(h, s, v);
        public static void RGBToHSV(Color c, out float h, out float s, out float v) => U.Color.RGBToHSV(c, out h, out s, out v);

        [MethodImpl(Mathf.Inline)] public static Color operator +(Color a, Color b) => new Color(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator +(Color a, U.Color b) => new Color(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator +(U.Color a, Color b) => new Color(a.r + b.r, a.g + b.g, a.b + b.b, a.a + b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator -(Color a, Color b) => new Color(a.r - b.r, a.g - b.g, a.b - b.b, a.a - b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator -(Color a, U.Color b) => new Color(a.r - b.r, a.g - b.g, a.b - b.b, a.a - b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator -(U.Color a, Color b) => new Color(a.r - b.r, a.g - b.g, a.b - b.b, a.a - b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator *(Color a, Color b) => new Color(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator *(Color a, U.Color b) => new Color(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator *(U.Color a, Color b) => new Color(a.r * b.r, a.g * b.g, a.b * b.b, a.a * b.a);
        [MethodImpl(Mathf.Inline)] public static Color operator *(Color a, float d) => new Color(a.r * d, a.g * d, a.b * d, a.a * d);
        [MethodImpl(Mathf.Inline)] public static Color operator *(float d, Color a) => new Color(a.r * d, a.g * d, a.b * d, a.a * d);
        [MethodImpl(Mathf.Inline)] public static Color operator /(Color a, float d) => new Color(a.r / d, a.g / d, a.b / d, a.a / d);
        public static bool operator ==(Color a, Color b) { float dx = a.r - b.r, dy = a.g - b.g, dz = a.b - b.b, dw = a.a - b.a; return dx * dx + dy * dy + dz * dz + dw * dw < 9.99999944E-11f; }
        public static bool operator !=(Color a, Color b) => !(a == b);
        public static bool operator ==(Color a, U.Color b) { float dx = a.r - b.r, dy = a.g - b.g, dz = a.b - b.b, dw = a.a - b.a; return dx * dx + dy * dy + dz * dz + dw * dw < 9.99999944E-11f; }
        public static bool operator !=(Color a, U.Color b) => !(a == b);
        public static bool operator ==(U.Color a, Color b) { float dx = a.r - b.r, dy = a.g - b.g, dz = a.b - b.b, dw = a.a - b.a; return dx * dx + dy * dy + dz * dz + dw * dw < 9.99999944E-11f; }
        public static bool operator !=(U.Color a, Color b) => !(a == b);

        [MethodImpl(Mathf.Inline)] public static implicit operator U.Color(Color c) => new U.Color { r = c.r, g = c.g, b = c.b, a = c.a };
        [MethodImpl(Mathf.Inline)] public static implicit operator Color(U.Color c) => new Color(c.r, c.g, c.b, c.a);
        [MethodImpl(Mathf.Inline)] public static implicit operator U.Vector4(Color c) => new U.Vector4 { x = c.r, y = c.g, z = c.b, w = c.a };
        [MethodImpl(Mathf.Inline)] public static implicit operator Color(U.Vector4 v) => new Color(v.x, v.y, v.z, v.w);
        [MethodImpl(Mathf.Inline)] public static implicit operator Color(U.Color32 c) => new Color(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f);
        public static implicit operator U.Color32(Color c) => new U.Color32 { r = Byte(c.r), g = Byte(c.g), b = Byte(c.b), a = Byte(c.a) };
        private static byte Byte(float v) => (byte)Math.Round(Mathf.Clamp01(v) * 255f);

        public bool Equals(Color o) => r == o.r && g == o.g && b == o.b && a == o.a;
        public override bool Equals(object o) => o is Color c && Equals(c);
        public override int GetHashCode() => r.GetHashCode() ^ (g.GetHashCode() << 2) ^ (b.GetHashCode() >> 2) ^ (a.GetHashCode() >> 1);
        public override string ToString() => ((U.Color)this).ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Quaternion : IEquatable<Quaternion>
    {
        public float x, y, z, w;

        [MethodImpl(Mathf.Inline)] public Quaternion(float x, float y, float z, float w) { this.x = x; this.y = y; this.z = z; this.w = w; }

        public static Quaternion identity => new Quaternion(0f, 0f, 0f, 1f);

        /// <summary>Degrees, Unity's order: around Z, then X, then Y.</summary>
        public static Quaternion Euler(float x, float y, float z)
        {
            const float half = Mathf.Deg2Rad * 0.5f;
            float sx = 0f, cx = 1f, sy = 0f, cy = 1f, sz = 0f, cz = 1f;
            if (x != 0f) { sx = Mathf.Sin(x * half); cx = Mathf.Cos(x * half); }
            if (y != 0f) { sy = Mathf.Sin(y * half); cy = Mathf.Cos(y * half); }
            if (z != 0f) { sz = Mathf.Sin(z * half); cz = Mathf.Cos(z * half); }
            return new Quaternion(cy * sx * cz + sy * cx * sz, sy * cx * cz - cy * sx * sz, cy * cx * sz - sy * sx * cz, cy * cx * cz + sy * sx * sz);
        }
        public static Quaternion Euler(Vector3 e) => Euler(e.x, e.y, e.z);

        public static Quaternion AngleAxis(float angle, Vector3 axis)
        {
            float m = axis.magnitude;
            if (m <= 1e-6f) return identity;
            float h = angle * Mathf.Deg2Rad * 0.5f, s = Mathf.Sin(h) / m;
            return new Quaternion(axis.x * s, axis.y * s, axis.z * s, Mathf.Cos(h));
        }

        // Rare in this mod: the engine does these.
        public static Quaternion LookRotation(Vector3 forward) => U.Quaternion.LookRotation(forward);
        public static Quaternion LookRotation(Vector3 forward, Vector3 up) => U.Quaternion.LookRotation(forward, up);
        public static Quaternion Lerp(Quaternion a, Quaternion b, float t) => U.Quaternion.Lerp(a, b, t);
        public static Quaternion Slerp(Quaternion a, Quaternion b, float t) => U.Quaternion.Slerp(a, b, t);
        public static Quaternion Inverse(Quaternion q) => U.Quaternion.Inverse(q);
        public Vector3 eulerAngles => ((U.Quaternion)this).eulerAngles;

        public static float Dot(Quaternion a, Quaternion b) => a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w;

        public static Quaternion operator *(Quaternion a, Quaternion b) => new Quaternion(
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
            a.w * b.y + a.y * b.w + a.z * b.x - a.x * b.z,
            a.w * b.z + a.z * b.w + a.x * b.y - a.y * b.x,
            a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);

        public static Vector3 operator *(Quaternion q, Vector3 p)
        {
            float x2 = q.x * 2f, y2 = q.y * 2f, z2 = q.z * 2f;
            float xx = q.x * x2, yy = q.y * y2, zz = q.z * z2, xy = q.x * y2, xz = q.x * z2, yz = q.y * z2;
            float wx = q.w * x2, wy = q.w * y2, wz = q.w * z2;
            return new Vector3(
                (1f - (yy + zz)) * p.x + (xy - wz) * p.y + (xz + wy) * p.z,
                (xy + wz) * p.x + (1f - (xx + zz)) * p.y + (yz - wx) * p.z,
                (xz - wy) * p.x + (yz + wx) * p.y + (1f - (xx + yy)) * p.z);
        }

        public static bool operator ==(Quaternion a, Quaternion b) => Dot(a, b) > 0.999999f;
        public static bool operator !=(Quaternion a, Quaternion b) => !(a == b);

        [MethodImpl(Mathf.Inline)] public static implicit operator U.Quaternion(Quaternion q) => new U.Quaternion { x = q.x, y = q.y, z = q.z, w = q.w };
        [MethodImpl(Mathf.Inline)] public static implicit operator Quaternion(U.Quaternion q) => new Quaternion(q.x, q.y, q.z, q.w);

        public bool Equals(Quaternion o) => x == o.x && y == o.y && z == o.z && w == o.w;
        public override bool Equals(object o) => o is Quaternion q && Equals(q);
        public override int GetHashCode() => x.GetHashCode() ^ (y.GetHashCode() << 2) ^ (z.GetHashCode() >> 2) ^ (w.GetHashCode() >> 1);
        public override string ToString() => ((U.Quaternion)this).ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Bounds
    {
        private Vector3 c, e;

        public Bounds(Vector3 center, Vector3 size) { c = center; e = size * 0.5f; }

        public Vector3 center { get => c; set => c = value; }
        public Vector3 extents { get => e; set => e = value; }
        public Vector3 size { get => e * 2f; set => e = value * 0.5f; }
        public Vector3 min { get => c - e; set => SetMinMax(value, max); }
        public Vector3 max { get => c + e; set => SetMinMax(min, value); }

        public void SetMinMax(Vector3 min, Vector3 max) { e = (max - min) * 0.5f; c = min + e; }
        public void Encapsulate(Vector3 p) => SetMinMax(Vector3.Min(min, p), Vector3.Max(max, p));
        public void Encapsulate(Bounds b) { Encapsulate(b.min); Encapsulate(b.max); }
        public void Expand(float amount) { amount *= 0.5f; e += new Vector3(amount, amount, amount); }
        public bool Contains(Vector3 p) =>
            Mathf.Abs(p.x - c.x) <= e.x && Mathf.Abs(p.y - c.y) <= e.y && Mathf.Abs(p.z - c.z) <= e.z;
        public bool Intersects(Bounds b)
        {
            Vector3 a0 = min, a1 = max, b0 = b.min, b1 = b.max;
            return a0.x <= b1.x && a1.x >= b0.x && a0.y <= b1.y && a1.y >= b0.y && a0.z <= b1.z && a1.z >= b0.z;
        }
        public float SqrDistance(Vector3 p)
        {
            float dx = Mathf.Max(Mathf.Abs(p.x - c.x) - e.x, 0f), dy = Mathf.Max(Mathf.Abs(p.y - c.y) - e.y, 0f), dz = Mathf.Max(Mathf.Abs(p.z - c.z) - e.z, 0f);
            return dx * dx + dy * dy + dz * dz;
        }

        public static implicit operator U.Bounds(Bounds b) => new U.Bounds { m_Center = b.c, m_Extents = b.e };
        public static implicit operator Bounds(U.Bounds b) => new Bounds { c = b.m_Center, e = b.m_Extents };

        public override string ToString() => ((U.Bounds)this).ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public float x, y, width, height;

        [MethodImpl(Mathf.Inline)] public Rect(float x, float y, float width, float height) { this.x = x; this.y = y; this.width = width; this.height = height; }

        public float xMin => x;
        public float yMin => y;
        public float xMax => x + width;
        public float yMax => y + height;
        public Vector2 center => new Vector2(x + width / 2f, y + height / 2f);
        public Vector2 position => new Vector2(x, y);
        public Vector2 size => new Vector2(width, height);
        public bool Contains(Vector2 p) => p.x >= x && p.x < x + width && p.y >= y && p.y < y + height;

        [MethodImpl(Mathf.Inline)] public static implicit operator U.Rect(Rect r) => new U.Rect { m_XMin = r.x, m_YMin = r.y, m_Width = r.width, m_Height = r.height };
        [MethodImpl(Mathf.Inline)] public static implicit operator Rect(U.Rect r) => new Rect(r.m_XMin, r.m_YMin, r.m_Width, r.m_Height);

        public override string ToString() => ((U.Rect)this).ToString();
    }

    /// <summary>Column-major like Unity's own (m[row][column]).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix4x4
    {
        public float m00, m10, m20, m30, m01, m11, m21, m31, m02, m12, m22, m32, m03, m13, m23, m33;

        public static Matrix4x4 identity => new Matrix4x4 { m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f };
        public static Matrix4x4 Translate(Vector3 t) => new Matrix4x4 { m00 = 1f, m11 = 1f, m22 = 1f, m33 = 1f, m03 = t.x, m13 = t.y, m23 = t.z };
        public static Matrix4x4 Scale(Vector3 s) => new Matrix4x4 { m00 = s.x, m11 = s.y, m22 = s.z, m33 = 1f };
        /// <summary>Translation with one scale for all axes, no rotation (light shells, fog).</summary>
        public static Matrix4x4 Shell(Vector3 t, float s) => new Matrix4x4 { m00 = s, m11 = s, m22 = s, m33 = 1f, m03 = t.x, m13 = t.y, m23 = t.z };
        public static Matrix4x4 Rotate(Quaternion q) => TRS(default, q, Vector3.one);

        public static Matrix4x4 TRS(Vector3 t, Quaternion q, Vector3 s)
        {
            float x2 = q.x * 2f, y2 = q.y * 2f, z2 = q.z * 2f;
            float xx = q.x * x2, yy = q.y * y2, zz = q.z * z2, xy = q.x * y2, xz = q.x * z2, yz = q.y * z2;
            float wx = q.w * x2, wy = q.w * y2, wz = q.w * z2;
            return new Matrix4x4
            {
                m00 = (1f - (yy + zz)) * s.x, m10 = (xy + wz) * s.x, m20 = (xz - wy) * s.x,
                m01 = (xy - wz) * s.y, m11 = (1f - (xx + zz)) * s.y, m21 = (yz + wx) * s.y,
                m02 = (xz + wy) * s.z, m12 = (yz - wx) * s.z, m22 = (1f - (xx + yy)) * s.z,
                m03 = t.x, m13 = t.y, m23 = t.z, m33 = 1f
            };
        }

        /// <summary>OpenGL convention, as UnityEngine.Matrix4x4.Perspective. <paramref name="fov"/> in degrees, vertical.</summary>
        public static Matrix4x4 Perspective(float fov, float aspect, float near, float far)
        {
            float cot = 1f / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad), d = near - far;
            return new Matrix4x4 { m00 = cot / aspect, m11 = cot, m22 = (far + near) / d, m23 = 2f * near * far / d, m32 = -1f };
        }

        public static Matrix4x4 operator *(in Matrix4x4 a, in Matrix4x4 b) => new Matrix4x4
        {
            m00 = a.m00 * b.m00 + a.m01 * b.m10 + a.m02 * b.m20 + a.m03 * b.m30,
            m01 = a.m00 * b.m01 + a.m01 * b.m11 + a.m02 * b.m21 + a.m03 * b.m31,
            m02 = a.m00 * b.m02 + a.m01 * b.m12 + a.m02 * b.m22 + a.m03 * b.m32,
            m03 = a.m00 * b.m03 + a.m01 * b.m13 + a.m02 * b.m23 + a.m03 * b.m33,
            m10 = a.m10 * b.m00 + a.m11 * b.m10 + a.m12 * b.m20 + a.m13 * b.m30,
            m11 = a.m10 * b.m01 + a.m11 * b.m11 + a.m12 * b.m21 + a.m13 * b.m31,
            m12 = a.m10 * b.m02 + a.m11 * b.m12 + a.m12 * b.m22 + a.m13 * b.m32,
            m13 = a.m10 * b.m03 + a.m11 * b.m13 + a.m12 * b.m23 + a.m13 * b.m33,
            m20 = a.m20 * b.m00 + a.m21 * b.m10 + a.m22 * b.m20 + a.m23 * b.m30,
            m21 = a.m20 * b.m01 + a.m21 * b.m11 + a.m22 * b.m21 + a.m23 * b.m31,
            m22 = a.m20 * b.m02 + a.m21 * b.m12 + a.m22 * b.m22 + a.m23 * b.m32,
            m23 = a.m20 * b.m03 + a.m21 * b.m13 + a.m22 * b.m23 + a.m23 * b.m33,
            m30 = a.m30 * b.m00 + a.m31 * b.m10 + a.m32 * b.m20 + a.m33 * b.m30,
            m31 = a.m30 * b.m01 + a.m31 * b.m11 + a.m32 * b.m21 + a.m33 * b.m31,
            m32 = a.m30 * b.m02 + a.m31 * b.m12 + a.m32 * b.m22 + a.m33 * b.m32,
            m33 = a.m30 * b.m03 + a.m31 * b.m13 + a.m32 * b.m23 + a.m33 * b.m33
        };

        /// <summary>General inverse (cofactors in double precision). A matrix without an inverse gives zero, as in Unity.</summary>
        public Matrix4x4 inverse
        {
            get
            {
                double a = m00, b = m01, c = m02, d = m03, e = m10, f = m11, g = m12, h = m13;
                double i = m20, j = m21, k = m22, l = m23, m = m30, n = m31, o = m32, p = m33;
                double kplo = k * p - l * o, jpln = j * p - l * n, jokn = j * o - k * n;
                double iplm = i * p - l * m, iokm = i * o - k * m, injm = i * n - j * m;
                double c0 = f * kplo - g * jpln + h * jokn, c1 = -(e * kplo - g * iplm + h * iokm);
                double c2 = e * jpln - f * iplm + h * injm, c3 = -(e * jokn - f * iokm + g * injm);
                double det = a * c0 + b * c1 + c * c2 + d * c3;
                if (det == 0.0) return default;
                double r = 1.0 / det;
                double gpho = g * p - h * o, fphn = f * p - h * n, fogn = f * o - g * n;
                double ephm = e * p - h * m, eogm = e * o - g * m, enfm = e * n - f * m;
                double glhk = g * l - h * k, flhj = f * l - h * j, fkgj = f * k - g * j;
                double elhi = e * l - h * i, ekgi = e * k - g * i, ejfi = e * j - f * i;
                return new Matrix4x4
                {
                    m00 = (float)(c0 * r), m10 = (float)(c1 * r), m20 = (float)(c2 * r), m30 = (float)(c3 * r),
                    m01 = (float)(-(b * kplo - c * jpln + d * jokn) * r), m11 = (float)((a * kplo - c * iplm + d * iokm) * r),
                    m21 = (float)(-(a * jpln - b * iplm + d * injm) * r), m31 = (float)((a * jokn - b * iokm + c * injm) * r),
                    m02 = (float)((b * gpho - c * fphn + d * fogn) * r), m12 = (float)(-(a * gpho - c * ephm + d * eogm) * r),
                    m22 = (float)((a * fphn - b * ephm + d * enfm) * r), m32 = (float)(-(a * fogn - b * eogm + c * enfm) * r),
                    m03 = (float)(-(b * glhk - c * flhj + d * fkgj) * r), m13 = (float)((a * glhk - c * elhi + d * ekgi) * r),
                    m23 = (float)(-(a * flhj - b * elhi + d * ejfi) * r), m33 = (float)((a * fkgj - b * ekgi + c * ejfi) * r)
                };
            }
        }

        /// <summary>Affine part only (last row 0 0 0 1).</summary>
        public Vector3 MultiplyPoint3x4(Vector3 p) => new Vector3(
            m00 * p.x + m01 * p.y + m02 * p.z + m03,
            m10 * p.x + m11 * p.y + m12 * p.z + m13,
            m20 * p.x + m21 * p.y + m22 * p.z + m23);

        public static implicit operator U.Matrix4x4(in Matrix4x4 m) => new U.Matrix4x4
        {
            m00 = m.m00, m10 = m.m10, m20 = m.m20, m30 = m.m30, m01 = m.m01, m11 = m.m11, m21 = m.m21, m31 = m.m31,
            m02 = m.m02, m12 = m.m12, m22 = m.m22, m32 = m.m32, m03 = m.m03, m13 = m.m13, m23 = m.m23, m33 = m.m33
        };
    }
}
