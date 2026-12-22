// Nightfall - Copyright (C) 2026 DaUnknown-0
// Licensed under GPL-3.0-or-later. See LICENSE for details.

/*
 * NfExtraOption - one more host-synchronised TOR option of this mod, registered the same way as the
 * 3D Mode (NightfallOptions): by reflection on TheOtherRoles.CustomOption, string[] overload, moved to
 * the end of TOR's list. Ids from the Nightfall block 1700-1719 (ID-Registry.md).
 *
 * The string[] overload always starts at index 0, so the first label is the default.
 * Without TOR the option keeps its default (index 0) and Selection says so.
 */

using System;
using System.Reflection;

namespace Nightfall;

internal sealed class NfExtraOption
{
    public readonly int Id;
    public readonly string Name;
    public readonly string[] Labels;
    private object option;
    private HarmonyLib.AccessTools.FieldRef<object, int> selection;
    private bool tried;
    private int attempts;
    /// Autotest only: overrides the selection while >= 0.
    public int DiagSelection = -1;

    public NfExtraOption(int id, string name, string[] labels) { Id = id; Name = name; Labels = labels; }

    public int Selection
    {
        get
        {
            if (DiagSelection >= 0) return DiagSelection;
            try
            {
                if (option != null && selection != null)
                {
                    int sel = selection(option);
                    if (sel >= 0 && sel < Labels.Length) return sel;
                }
            }
            catch { }
            return 0;
        }
    }

    public void TryRegister()
    {
        if (tried) return;
        if (++attempts > 120) { tried = true; return; }
        Type customOption = null;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try { customOption = asm.GetType("TheOtherRoles.CustomOption", false); if (customOption != null) break; }
            catch { }
        }
        if (customOption == null) return;
        tried = true;
        try
        {
            var enumType = customOption.GetNestedType("CustomOptionType");
            MethodInfo create = null;
            foreach (var m in customOption.GetMethods(BindingFlags.Public | BindingFlags.Static))
            {
                if (m.Name != "Create") continue;
                var p = m.GetParameters();
                if (p.Length >= 4 && p[3].ParameterType == typeof(string[])) { create = m; break; }
            }
            if (enumType == null || create == null) throw new MissingMethodException("CustomOption.Create(string[])");
            var ps = create.GetParameters();
            var args = new object[ps.Length];
            args[0] = Id;
            args[1] = Enum.Parse(enumType, "General");
            args[2] = Name;
            args[3] = Labels;
            for (int i = 4; i < ps.Length; i++)
                args[i] = ps[i].HasDefaultValue ? ps[i].DefaultValue
                    : (ps[i].ParameterType.IsValueType ? Activator.CreateInstance(ps[i].ParameterType) : null);
            option = create.Invoke(null, args);
            HostOptionGate.Add(option);
            selection = Peek.Of<int>(customOption.GetField("selection", BindingFlags.Public | BindingFlags.Instance));
            try
            {
                var fOptions = customOption.GetField("options", BindingFlags.Public | BindingFlags.Static);
                if (fOptions?.GetValue(null) is System.Collections.IList list)
                {
                    int idx = list.IndexOf(option);
                    if (idx >= 0 && idx != list.Count - 1) { list.RemoveAt(idx); list.Add(option); }
                }
            }
            catch { }
            NightfallPlugin.Logger?.LogInfo($"[Nightfall] option '{Name}' registered as TOR option {Id}.");
        }
        catch (Exception e)
        {
            option = null;
            selection = null;
            NightfallPlugin.Logger?.LogWarning($"[Nightfall] could not register option '{Name}' ({e.Message}); it stays at '{Labels[0]}'.");
        }
    }
}
