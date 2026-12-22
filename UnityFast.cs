// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * The few engine properties that run every frame, called at their native address.
 *
 * Through the interop layer Time.time, transform.position or activeSelf is an il2cpp_runtime_invoke with a boxed
 * return value that stays on the Il2Cpp heap until its next collection. The engine functions behind them are plain C
 * functions; called directly they cost a few nanoseconds and allocate nothing. The results are the engine's own.
 *
 *   - Time, Input and Screen of this namespace win over the ones from "using UnityEngine", like the types in UnityMath.cs.
 *   - A function that cannot be resolved falls back to the ordinary call.
 *   - The native side throws C++ exceptions for a destroyed object, and those must never cross into .NET. Everything
 *     here checks the native pointer first and leaves a dead object to the ordinary call, which throws as usual.
 */
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using U = UnityEngine;

namespace Nightfall
{
    internal static unsafe class Native
    {
        internal static IntPtr Icall(string name)
        {
            try { return IL2CPP.il2cpp_resolve_icall("UnityEngine." + name); }
            catch { return IntPtr.Zero; }
        }

        private static readonly int cachedPtr = Offset<U.Object>("m_CachedPtr");

        /// <summary>Offset of an instance field, 0 when it cannot be found.</summary>
        internal static int Offset<T>(string name)
        {
            try
            {
                RuntimeHelpers.RunClassConstructor(typeof(T).TypeHandle);
                IntPtr f = IL2CPP.il2cpp_class_get_field_from_name(Il2CppClassPointerStore<T>.NativeClassPtr, name);
                return f == IntPtr.Zero ? 0 : (int)IL2CPP.il2cpp_field_get_offset(f);
            }
            catch { return 0; }
        }

        /// <summary>Il2Cpp pointer of a living Unity object; Zero for null and for a destroyed one.</summary>
        [MethodImpl(Mathf.Inline)]
        internal static IntPtr Ptr(U.Object o)
        {
            if (o is null) return IntPtr.Zero;
            IntPtr p = o.Pointer;
            return (cachedPtr != 0 ? *(IntPtr*)(p + cachedPtr) : o.m_CachedPtr) != IntPtr.Zero ? p : IntPtr.Zero;
        }

        /// <summary>The same for a pointer the engine handed out.</summary>
        [MethodImpl(Mathf.Inline)]
        internal static IntPtr Live(IntPtr p) =>
            p != IntPtr.Zero && cachedPtr != 0 && *(IntPtr*)(p + cachedPtr) != IntPtr.Zero ? p : IntPtr.Zero;
    }

    internal static unsafe class Time
    {
        private static readonly delegate* unmanaged[Cdecl]<float> fTime = F("time"), fDelta = F("deltaTime"),
            fUnscaled = F("unscaledTime"), fUnscaledDelta = F("unscaledDeltaTime"), fReal = F("realtimeSinceStartup"),
            fFixedDelta = F("fixedDeltaTime"), fLevel = F("timeSinceLevelLoad");
        private static readonly delegate* unmanaged[Cdecl]<int> fFrame = (delegate* unmanaged[Cdecl]<int>)Native.Icall("Time::get_frameCount");

        private static delegate* unmanaged[Cdecl]<float> F(string name) => (delegate* unmanaged[Cdecl]<float>)Native.Icall("Time::get_" + name);

        public static float time => fTime != null ? fTime() : U.Time.time;
        public static float deltaTime => fDelta != null ? fDelta() : U.Time.deltaTime;
        public static float unscaledTime => fUnscaled != null ? fUnscaled() : U.Time.unscaledTime;
        public static float unscaledDeltaTime => fUnscaledDelta != null ? fUnscaledDelta() : U.Time.unscaledDeltaTime;
        public static float realtimeSinceStartup => fReal != null ? fReal() : U.Time.realtimeSinceStartup;
        public static float fixedDeltaTime => fFixedDelta != null ? fFixedDelta() : U.Time.fixedDeltaTime;
        public static float timeSinceLevelLoad => fLevel != null ? fLevel() : U.Time.timeSinceLevelLoad;
        public static int frameCount => fFrame != null ? fFrame() : U.Time.frameCount;
        public static float timeScale { get => U.Time.timeScale; set => U.Time.timeScale = value; }
        public static int captureFramerate { get => U.Time.captureFramerate; set => U.Time.captureFramerate = value; }
    }

    internal static unsafe class Input
    {
        private static readonly delegate* unmanaged[Cdecl]<int, byte> fKey = F("GetKeyInt"), fKeyDown = F("GetKeyDownInt"),
            fKeyUp = F("GetKeyUpInt"), fMouse = F("GetMouseButton"), fMouseDown = F("GetMouseButtonDown"), fMouseUp = F("GetMouseButtonUp");
        private static readonly delegate* unmanaged[Cdecl]<byte> fAny = (delegate* unmanaged[Cdecl]<byte>)Native.Icall("Input::get_anyKey"),
            fAnyDown = (delegate* unmanaged[Cdecl]<byte>)Native.Icall("Input::get_anyKeyDown");
        private static readonly delegate* unmanaged[Cdecl]<Vector3*, void> fMousePos =
            (delegate* unmanaged[Cdecl]<Vector3*, void>)Native.Icall("Input::get_mousePosition_Injected");
        private static readonly delegate* unmanaged[Cdecl]<Vector2*, void> fScroll =
            (delegate* unmanaged[Cdecl]<Vector2*, void>)Native.Icall("Input::get_mouseScrollDelta_Injected");

        private static delegate* unmanaged[Cdecl]<int, byte> F(string name) => (delegate* unmanaged[Cdecl]<int, byte>)Native.Icall("Input::" + name);

        public static bool GetKey(U.KeyCode k) => fKey != null ? fKey((int)k) != 0 : U.Input.GetKey(k);
        public static bool GetKeyDown(U.KeyCode k) => fKeyDown != null ? fKeyDown((int)k) != 0 : U.Input.GetKeyDown(k);
        public static bool GetKeyUp(U.KeyCode k) => fKeyUp != null ? fKeyUp((int)k) != 0 : U.Input.GetKeyUp(k);
        // 0 to 2 are the buttons the engine takes without throwing
        public static bool GetMouseButton(int b) => fMouse != null && (uint)b <= 2 ? fMouse(b) != 0 : U.Input.GetMouseButton(b);
        public static bool GetMouseButtonDown(int b) => fMouseDown != null && (uint)b <= 2 ? fMouseDown(b) != 0 : U.Input.GetMouseButtonDown(b);
        public static bool GetMouseButtonUp(int b) => fMouseUp != null && (uint)b <= 2 ? fMouseUp(b) != 0 : U.Input.GetMouseButtonUp(b);
        public static bool anyKey => fAny != null ? fAny() != 0 : U.Input.anyKey;
        public static bool anyKeyDown => fAnyDown != null ? fAnyDown() != 0 : U.Input.anyKeyDown;
        public static Vector3 mousePosition
        {
            get { if (fMousePos == null) return U.Input.mousePosition; Vector3 v; fMousePos(&v); return v; }
        }
        public static Vector2 mouseScrollDelta
        {
            get { if (fScroll == null) return U.Input.mouseScrollDelta; Vector2 v; fScroll(&v); return v; }
        }
        public static string inputString => U.Input.inputString;
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, float> fAxis = (delegate* unmanaged[Cdecl]<IntPtr, float>)Native.Icall("Input::GetAxis"),
            fAxisRaw = (delegate* unmanaged[Cdecl]<IntPtr, float>)Native.Icall("Input::GetAxisRaw");
        private static readonly System.Collections.Generic.Dictionary<string, IntPtr> axes = new();

        public static float GetAxis(string axis) => Axis(axis, false);
        public static float GetAxisRaw(string axis) => Axis(axis, true);

        // The axis name is made an Il2Cpp string once and kept, instead of once per frame. The first call goes the
        // ordinary way: an axis the game does not know throws there and is never asked directly.
        private static float Axis(string axis, bool raw)
        {
            if (fAxis == null || fAxisRaw == null) return raw ? U.Input.GetAxisRaw(axis) : U.Input.GetAxis(axis);
            if (!axes.TryGetValue(axis, out IntPtr name))
            {
                float v = raw ? U.Input.GetAxisRaw(axis) : U.Input.GetAxis(axis);
                name = IL2CPP.ManagedStringToIl2Cpp(axis);
                IL2CPP.il2cpp_gchandle_new(name, true);
                axes[axis] = name;
                return v;
            }
            return raw ? fAxisRaw(name) : fAxis(name);
        }
    }

    internal static unsafe class Screen
    {
        private static readonly delegate* unmanaged[Cdecl]<int> fWidth = (delegate* unmanaged[Cdecl]<int>)Native.Icall("Screen::get_width"),
            fHeight = (delegate* unmanaged[Cdecl]<int>)Native.Icall("Screen::get_height");

        public static int width => fWidth != null ? fWidth() : U.Screen.width;
        public static int height => fHeight != null ? fHeight() : U.Screen.height;
        public static bool fullScreen { get => U.Screen.fullScreen; set => U.Screen.fullScreen = value; }
        public static U.Resolution currentResolution => U.Screen.currentResolution;
    }

    /// <summary>Typed access to a field found by reflection: no FieldInfo.GetValue and no box per read.</summary>
    internal static class Peek
    {
        /// <summary>Null when the field is missing, is a constant or has another type.</summary>
        public static AccessTools.FieldRef<F> Static<F>(FieldInfo f)
        {
            if (f == null || !f.IsStatic || f.IsLiteral || f.FieldType != typeof(F)) return null;
            try { return AccessTools.StaticFieldRefAccess<F>(f); } catch { return null; }
        }
        public static AccessTools.FieldRef<object, F> Of<F>(FieldInfo f)
        {
            if (f == null || f.IsStatic || f.FieldType != typeof(F) || f.DeclaringType == null || f.DeclaringType.IsValueType) return null;
            try { return AccessTools.FieldRefAccess<object, F>(f); } catch { return null; }
        }
    }

    internal static unsafe class Engine
    {
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, byte>
            behLive = B("Behaviour::get_isActiveAndEnabled"),
            goSelf = B("GameObject::get_activeSelf"), goScene = B("GameObject::get_activeInHierarchy"),
            behGet = B("Behaviour::get_enabled"), rendGet = B("Renderer::get_enabled"),
            flipXGet = B("SpriteRenderer::get_flipX"), flipYGet = B("SpriteRenderer::get_flipY");
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, byte, void>
            goSet = S("GameObject::SetActive"), behSet = S("Behaviour::set_enabled"), rendSet = S("Renderer::set_enabled"),
            flipXSet = S("SpriteRenderer::set_flipX"), flipYSet = S("SpriteRenderer::set_flipY");
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, IntPtr>
            compTransform = P("Component::get_transform"), goTransform = P("GameObject::get_transform"),
            compObject = P("Component::get_gameObject"), spriteGet = P("SpriteRenderer::get_sprite");
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, float*, void>
            posGet = V("Transform::get_position"), posSet = V("Transform::set_position"),
            localGet = V("Transform::get_localPosition"), localSet = V("Transform::set_localPosition"),
            scaleGet = V("Transform::get_localScale"), scaleSet = V("Transform::set_localScale"),
            rotGet = V("Transform::get_rotation"), rotSet = V("Transform::set_rotation"),
            localRotGet = V("Transform::get_localRotation"), localRotSet = V("Transform::set_localRotation"),
            colorGet = V("SpriteRenderer::get_color"), colorSet = V("SpriteRenderer::set_color"),
            lossyGet = V("Transform::get_lossyScale"),
            offsetGet = V("Collider2D::get_offset"), boundsGet = V("Renderer::get_bounds");

        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int> kidCount = (delegate* unmanaged[Cdecl]<IntPtr, int>)Native.Icall("Transform::get_childCount");
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr> kidGet = (delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr>)Native.Icall("Transform::GetChild");
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int, byte> matHas = (delegate* unmanaged[Cdecl]<IntPtr, int, byte>)Native.Icall("Material::HasProperty");
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int, float> matFloat = (delegate* unmanaged[Cdecl]<IntPtr, int, float>)Native.Icall("Material::GetFloatImpl");
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int, float, void> matSetFloat = (delegate* unmanaged[Cdecl]<IntPtr, int, float, void>)Native.Icall("Material::SetFloatImpl");
        private static readonly delegate* unmanaged[Cdecl]<IntPtr, int, float*, void>
            matColor = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, void>)Native.Icall("Material::GetColorImpl_Injected"),
            matSetColor = (delegate* unmanaged[Cdecl]<IntPtr, int, float*, void>)Native.Icall("Material::SetColorImpl_Injected");
        private static readonly delegate* unmanaged[Cdecl]<int*, void> activeScene =
            (delegate* unmanaged[Cdecl]<int*, void>)Native.Icall("SceneManagement.SceneManager::GetActiveScene_Injected");

        private static delegate* unmanaged[Cdecl]<IntPtr, byte> B(string n) => (delegate* unmanaged[Cdecl]<IntPtr, byte>)Native.Icall(n);
        private static delegate* unmanaged[Cdecl]<IntPtr, byte, void> S(string n) => (delegate* unmanaged[Cdecl]<IntPtr, byte, void>)Native.Icall(n);
        private static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> P(string n) => (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)Native.Icall(n);
        private static delegate* unmanaged[Cdecl]<IntPtr, float*, void> V(string n) => (delegate* unmanaged[Cdecl]<IntPtr, float*, void>)Native.Icall(n + "_Injected");

        // The living transform or game object behind an object, without a wrapper; Zero sends the caller to the ordinary call.
        private static IntPtr Tr(U.Component c)
        {
            IntPtr p = Native.Ptr(c);
            return p == IntPtr.Zero || compTransform == null ? IntPtr.Zero : c is U.Transform ? p : Native.Live(compTransform(p));
        }
        private static IntPtr Tr(U.GameObject g)
        {
            IntPtr p = Native.Ptr(g);
            return p == IntPtr.Zero || goTransform == null ? IntPtr.Zero : Native.Live(goTransform(p));
        }
        private static IntPtr Go(U.Component c)
        {
            IntPtr p = Native.Ptr(c);
            return p == IntPtr.Zero || compObject == null ? IntPtr.Zero : Native.Live(compObject(p));
        }

        /// <summary>Same answer as "o != null" for a Unity object: destroyed counts as null.</summary>
        [MethodImpl(Mathf.Inline)]
        public static bool Alive(this U.Object o) => Native.Ptr(o) != IntPtr.Zero;

        // --- transform ---
        // transform.position
        public static Vector3 Pos(this U.Component c)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || posGet == null) return c.transform.position;
            Vector3 v; posGet(p, (float*)&v); return v;
        }
        public static void SetPos(this U.Component c, Vector3 v)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || posSet == null) c.transform.position = v; else posSet(p, (float*)&v);
        }
        public static Vector3 Pos(this U.GameObject g)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || posGet == null) return g.transform.position;
            Vector3 v; posGet(p, (float*)&v); return v;
        }
        public static void SetPos(this U.GameObject g, Vector3 v)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || posSet == null) g.transform.position = v; else posSet(p, (float*)&v);
        }
        // transform.localPosition
        public static Vector3 LocalPos(this U.Component c)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || localGet == null) return c.transform.localPosition;
            Vector3 v; localGet(p, (float*)&v); return v;
        }
        public static void SetLocalPos(this U.Component c, Vector3 v)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || localSet == null) c.transform.localPosition = v; else localSet(p, (float*)&v);
        }
        public static Vector3 LocalPos(this U.GameObject g)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || localGet == null) return g.transform.localPosition;
            Vector3 v; localGet(p, (float*)&v); return v;
        }
        public static void SetLocalPos(this U.GameObject g, Vector3 v)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || localSet == null) g.transform.localPosition = v; else localSet(p, (float*)&v);
        }
        // transform.localScale
        public static Vector3 Scale(this U.Component c)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || scaleGet == null) return c.transform.localScale;
            Vector3 v; scaleGet(p, (float*)&v); return v;
        }
        public static void SetScale(this U.Component c, Vector3 v)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || scaleSet == null) c.transform.localScale = v; else scaleSet(p, (float*)&v);
        }
        public static Vector3 Scale(this U.GameObject g)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || scaleGet == null) return g.transform.localScale;
            Vector3 v; scaleGet(p, (float*)&v); return v;
        }
        public static void SetScale(this U.GameObject g, Vector3 v)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || scaleSet == null) g.transform.localScale = v; else scaleSet(p, (float*)&v);
        }
        // transform.rotation
        public static Quaternion Rot(this U.Component c)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || rotGet == null) return c.transform.rotation;
            Quaternion v; rotGet(p, (float*)&v); return v;
        }
        public static void SetRot(this U.Component c, Quaternion v)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || rotSet == null) c.transform.rotation = v; else rotSet(p, (float*)&v);
        }
        public static Quaternion Rot(this U.GameObject g)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || rotGet == null) return g.transform.rotation;
            Quaternion v; rotGet(p, (float*)&v); return v;
        }
        public static void SetRot(this U.GameObject g, Quaternion v)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || rotSet == null) g.transform.rotation = v; else rotSet(p, (float*)&v);
        }
        // transform.localRotation
        public static Quaternion LocalRot(this U.Component c)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || localRotGet == null) return c.transform.localRotation;
            Quaternion v; localRotGet(p, (float*)&v); return v;
        }
        public static void SetLocalRot(this U.Component c, Quaternion v)
        {
            IntPtr p = Tr(c);
            if (p == IntPtr.Zero || localRotSet == null) c.transform.localRotation = v; else localRotSet(p, (float*)&v);
        }
        public static Quaternion LocalRot(this U.GameObject g)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || localRotGet == null) return g.transform.localRotation;
            Quaternion v; localRotGet(p, (float*)&v); return v;
        }
        public static void SetLocalRot(this U.GameObject g, Quaternion v)
        {
            IntPtr p = Tr(g);
            if (p == IntPtr.Zero || localRotSet == null) g.transform.localRotation = v; else localRotSet(p, (float*)&v);
        }

        /// <summary>Transform.lossyScale.</summary>
        public static Vector3 WorldScale(this U.Transform t)
        {
            IntPtr p = Native.Ptr(t);
            if (p == IntPtr.Zero || lossyGet == null) return t.lossyScale;
            Vector3 v; lossyGet(p, (float*)&v); return v;
        }
        /// <summary>Transform.childCount.</summary>
        public static int Kids(this U.Transform t)
        {
            IntPtr p = Native.Ptr(t);
            return p != IntPtr.Zero && kidCount != null ? kidCount(p) : t.childCount;
        }
        /// <summary>Pointer of a child, to compare it with a known one without a wrapper.</summary>
        public static IntPtr KidPtr(this U.Transform t, int i)
        {
            IntPtr p = Native.Ptr(t);
            return p != IntPtr.Zero && kidGet != null && kidCount != null && (uint)i < (uint)kidCount(p) ? kidGet(p, i) : t.GetChild(i).Pointer;
        }

        // --- material ---
        public static bool Has(this U.Material m, int id)
        {
            IntPtr p = Native.Ptr(m);
            return p != IntPtr.Zero && matHas != null ? matHas(p, id) != 0 : m.HasProperty(id);
        }
        public static float Num(this U.Material m, int id)
        {
            IntPtr p = Native.Ptr(m);
            return p != IntPtr.Zero && matFloat != null ? matFloat(p, id) : m.GetFloat(id);
        }
        public static void SetNum(this U.Material m, int id, float v)
        {
            IntPtr p = Native.Ptr(m);
            if (p == IntPtr.Zero || matSetFloat == null) m.SetFloat(id, v); else matSetFloat(p, id, v);
        }
        public static Color Col(this U.Material m, int id)
        {
            IntPtr p = Native.Ptr(m);
            if (p == IntPtr.Zero || matColor == null) return m.GetColor(id);
            Color c; matColor(p, id, (float*)&c); return c;
        }
        public static void SetCol(this U.Material m, int id, Color c)
        {
            IntPtr p = Native.Ptr(m);
            if (p == IntPtr.Zero || matSetColor == null) m.SetColor(id, c); else matSetColor(p, id, (float*)&c);
        }

        /// <summary>SceneManager.GetActiveScene().handle.</summary>
        public static int SceneHandle
        {
            get
            {
                if (activeScene == null) return U.SceneManagement.SceneManager.GetActiveScene().handle;
                int h; activeScene(&h); return h;
            }
        }

        // --- game object ---
        public static bool IsOn(this U.GameObject g)
        {
            IntPtr p = Native.Ptr(g);
            return p != IntPtr.Zero && goSelf != null ? goSelf(p) != 0 : g.activeSelf;
        }
        public static bool IsOn(this U.Component c)
        {
            IntPtr p = Go(c);
            return p != IntPtr.Zero && goSelf != null ? goSelf(p) != 0 : c.gameObject.activeSelf;
        }
        public static bool IsInScene(this U.GameObject g)
        {
            IntPtr p = Native.Ptr(g);
            return p != IntPtr.Zero && goScene != null ? goScene(p) != 0 : g.activeInHierarchy;
        }
        public static bool IsInScene(this U.Component c)
        {
            IntPtr p = Go(c);
            return p != IntPtr.Zero && goScene != null ? goScene(p) != 0 : c.gameObject.activeInHierarchy;
        }
        /// <summary>SetActive. Like in the engine nothing happens when the object already is in that state.</summary>
        public static void SetOn(this U.GameObject g, bool on)
        {
            IntPtr p = Native.Ptr(g);
            if (p == IntPtr.Zero || goSelf == null || goSelf(p) != 0 != on) g.SetActive(on);
        }
        public static void SetOn(this U.Component c, bool on)
        {
            IntPtr p = Go(c);
            if (p == IntPtr.Zero || goSelf == null || goSelf(p) != 0 != on) c.gameObject.SetActive(on);
        }

        // --- enabled ---
        public static bool IsEnabled(this U.Behaviour b)
        {
            IntPtr p = Native.Ptr(b);
            return p != IntPtr.Zero && behGet != null ? behGet(p) != 0 : b.enabled;
        }
        /// <summary>Behaviour.isActiveAndEnabled.</summary>
        public static bool IsLive(this U.Behaviour b)
        {
            IntPtr p = Native.Ptr(b);
            return p != IntPtr.Zero && behLive != null ? behLive(p) != 0 : b.isActiveAndEnabled;
        }
        public static void SetEnabled(this U.Behaviour b, bool on)
        {
            IntPtr p = Native.Ptr(b);
            if (p == IntPtr.Zero || behGet == null || behGet(p) != 0 != on) b.enabled = on;
        }
        public static bool IsEnabled(this U.Renderer r)
        {
            IntPtr p = Native.Ptr(r);
            return p != IntPtr.Zero && rendGet != null ? rendGet(p) != 0 : r.enabled;
        }
        public static void SetEnabled(this U.Renderer r, bool on)
        {
            IntPtr p = Native.Ptr(r);
            if (p == IntPtr.Zero || rendGet == null || rendSet == null) { r.enabled = on; return; }
            if (rendGet(p) != 0 != on) rendSet(p, on ? (byte)1 : (byte)0);
        }

        /// <summary>Renderer.bounds.</summary>
        public static Bounds Box(this U.Renderer r)
        {
            IntPtr p = Native.Ptr(r);
            if (p == IntPtr.Zero || boundsGet == null) return r.bounds;
            Bounds b; boundsGet(p, (float*)&b); return b;
        }

        // --- sprite renderer ---
        public static Color Tint(this U.SpriteRenderer r)
        {
            IntPtr p = Native.Ptr(r);
            if (p == IntPtr.Zero || colorGet == null) return r.color;
            Color c; colorGet(p, (float*)&c); return c;
        }
        public static void SetTint(this U.SpriteRenderer r, Color c)
        {
            IntPtr p = Native.Ptr(r);
            if (p == IntPtr.Zero || colorSet == null) r.color = c; else colorSet(p, (float*)&c);
        }
        public static bool FlipX(this U.SpriteRenderer r)
        {
            IntPtr p = Native.Ptr(r);
            return p != IntPtr.Zero && flipXGet != null ? flipXGet(p) != 0 : r.flipX;
        }
        public static void SetFlipX(this U.SpriteRenderer r, bool on)
        {
            IntPtr p = Native.Ptr(r);
            if (p == IntPtr.Zero || flipXSet == null) r.flipX = on; else flipXSet(p, on ? (byte)1 : (byte)0);
        }
        public static bool FlipY(this U.SpriteRenderer r)
        {
            IntPtr p = Native.Ptr(r);
            return p != IntPtr.Zero && flipYGet != null ? flipYGet(p) != 0 : r.flipY;
        }
        public static void SetFlipY(this U.SpriteRenderer r, bool on)
        {
            IntPtr p = Native.Ptr(r);
            if (p == IntPtr.Zero || flipYSet == null) r.flipY = on; else flipYSet(p, on ? (byte)1 : (byte)0);
        }
        /// <summary>Same answer as "r.sprite != null".</summary>
        public static bool HasSprite(this U.SpriteRenderer r)
        {
            IntPtr p = Native.Ptr(r);
            return p != IntPtr.Zero && spriteGet != null ? Native.Live(spriteGet(p)) != IntPtr.Zero : r.sprite.Alive();
        }
        /// <summary>The write goes to the engine only when another sprite is showing.</summary>
        public static void SetSprite(this U.SpriteRenderer r, U.Sprite s)
        {
            IntPtr p = Native.Ptr(r), sp = Native.Ptr(s);
            if (p == IntPtr.Zero || sp == IntPtr.Zero || spriteGet == null || spriteGet(p) != sp) r.sprite = s;
        }

        // --- players ---
        /// <summary>PlayerControl.Data: the getter answers with its cached info while that is alive and only searches otherwise.</summary>
        public static NetworkedPlayerInfo Info(this PlayerControl p)
        {
            var d = p.CachedPlayerData;
            return d.Alive() ? d : p.Data;
        }
        /// <summary>PlayerControl.GetTruePosition: the transform's position plus the offset of the collider.</summary>
        public static Vector2 TruePos(this PlayerControl p)
        {
            IntPtr t = Tr(p);
            if (t == IntPtr.Zero || posGet == null || offsetGet == null) return p.GetTruePosition();
            IntPtr col = Native.Ptr(p.Collider);
            if (col == IntPtr.Zero) return p.GetTruePosition();
            Vector3 v; posGet(t, (float*)&v);
            Vector2 o; offsetGet(col, (float*)&o);
            return new Vector2(v.x + o.x, v.y + o.y);
        }

        private static readonly int listItems = Native.Offset<Il2CppSystem.Collections.Generic.List<PlayerControl>>("_items"),
            listSize = Native.Offset<Il2CppSystem.Collections.Generic.List<PlayerControl>>("_size");
        private static PlayerControl[] everyone = Array.Empty<PlayerControl>();
        private static IntPtr[] everyonePtr = Array.Empty<IntPtr>();

        /// <summary>
        /// PlayerControl.AllPlayerControls as a managed array, for reading only. The same array comes back until somebody
        /// joins or leaves; then a new one is built, so a running loop keeps its own.
        /// </summary>
        public static PlayerControl[] Everyone
        {
            get
            {
                var list = PlayerControl.AllPlayerControls;
                if (list == null) return Array.Empty<PlayerControl>();
                if (listItems == 0 || listSize == 0) return list.ToArray();
                IntPtr l = list.Pointer;
                int n = *(int*)(l + listSize);
                IntPtr* items = n == 0 ? null : (IntPtr*)(*(IntPtr*)(l + listItems) + 4 * IntPtr.Size);   // behind the array header
                IntPtr[] known = everyonePtr;
                if (known.Length == n)
                {
                    int i = 0;
                    while (i < n && known[i] == items[i]) i++;
                    if (i == n) return everyone;
                }
                var ptr = new IntPtr[n];
                var all = new PlayerControl[n];
                for (int i = 0; i < n; i++)
                {
                    ptr[i] = items[i];
                    if (ptr[i] != IntPtr.Zero) all[i] = Il2CppInterop.Runtime.Runtime.Il2CppObjectPool.Get<PlayerControl>(ptr[i]);
                }
                everyone = all;
                everyonePtr = ptr;
                return all;
            }
        }
    }
}
