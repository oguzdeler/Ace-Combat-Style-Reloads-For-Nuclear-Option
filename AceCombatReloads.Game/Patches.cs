using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AceCombatReloads.Game;

public static class Patches
{
	[ThreadStatic]
	public static int SelfRearmDepth;

	private static Settings S => Plugin.Settings;

	public static void Apply(Harmony h)
	{
		Try(h, "CountermeasureManager.Rearm (no free flare refill)", AccessTools.Method(typeof(CountermeasureManager), "Rearm", (Type[])null, (Type[])null), "CountermeasureRearmPrefix");
		MethodInfo target = AccessTools.GetDeclaredMethods(typeof(Unit)).FirstOrDefault((MethodInfo m) => m.Name.StartsWith("UserCode_RpcRearm_", StringComparison.Ordinal));
		Try(h, "Unit.UserCode_RpcRearm_* (reload messages, client mirror)", target, "RpcRearmPrefix", null, "RpcRearmFinalizer");
		Try(h, "AircraftActionsReport.ReportText (hide reload messages)", AccessTools.Method(typeof(AircraftActionsReport), "ReportText", (Type[])null, (Type[])null), "ReportTextPrefix");
		Try(h, "Rearmer.ProcessRearmRequest (base rearm refills reserve)", AccessTools.Method(typeof(Rearmer), "ProcessRearmRequest", (Type[])null, (Type[])null), null, "ProcessRearmRequestPostfix");
		Try(h, "CountermeasureManager.RegisterCountermeasure", AccessTools.Method(typeof(CountermeasureManager), "RegisterCountermeasure", (Type[])null, (Type[])null), null, "RegisterCountermeasurePostfix");
		Try(h, "CountermeasureManager.DeregisterCountermeasure", AccessTools.Method(typeof(CountermeasureManager), "DeregisterCountermeasure", (Type[])null, (Type[])null), null, "DeregisterCountermeasurePostfix");
		Try(h, "WeaponStation.Rearm (JATO per-mount rearm & weaponIndex)", AccessTools.Method(typeof(WeaponStation), "Rearm", new Type[1] { typeof(int) }, (Type[])null), "WeaponStationRearmPrefix");
		Try(h, "MountedJATO.Rearm (prevent mass/drag/RCS stacking)", AccessTools.Method(typeof(MountedJATO), "Rearm", (Type[])null, (Type[])null), "MountedJatoRearmPrefix");
		Hud.ApplyPatches(h);
	}

	internal static void Try(Harmony h, string what, MethodBase target, string prefix = null, string postfix = null, string finalizer = null, Type owner = null)
	{
		if ((object)owner == null)
		{
			owner = typeof(Patches);
		}
		if (target == null)
		{
			Plugin.Log.LogError((object)("[patch] NOT FOUND: " + what + ". The game probably changed; this part of the mod is off."));
			return;
		}
		try
		{
			h.Patch(target, (prefix == null) ? ((HarmonyMethod)null) : new HarmonyMethod(AccessTools.Method(owner, prefix, (Type[])null, (Type[])null)), (postfix == null) ? ((HarmonyMethod)null) : new HarmonyMethod(AccessTools.Method(owner, postfix, (Type[])null, (Type[])null)), (HarmonyMethod)null, (finalizer == null) ? ((HarmonyMethod)null) : new HarmonyMethod(AccessTools.Method(owner, finalizer, (Type[])null, (Type[])null)), (HarmonyMethod)null);
			Plugin.Log.LogInfo((object)("[patch] ok: " + what));
		}
		catch (Exception arg)
		{
			Plugin.Log.LogError((object)$"[patch] FAILED: {what}: {arg}");
		}
	}

	private static bool IsSelf(Unit rearmer, Unit unit)
	{
		if ((Object)(object)rearmer != (Object)null && (Object)(object)unit != (Object)null)
		{
			return (Object)(object)rearmer == (Object)(object)unit;
		}
		return false;
	}

	private static bool CountermeasureRearmPrefix(RearmEventArgs e, Aircraft ___aircraft)
	{
		if (S.Enabled.Value)
		{
			return !IsSelf(e.Rearmer, (Unit)(object)___aircraft);
		}
		return true;
	}

	private static void RpcRearmPrefix(Unit __instance, RearmEventArgs args)
	{
		if (!S.Enabled.Value)
		{
			return;
		}
		bool flag = IsSelf(args.Rearmer, __instance);
		if (flag)
		{
			SelfRearmDepth++;
		}
		Aircraft val = (Aircraft)(object)((__instance is Aircraft) ? __instance : null);
		if (val != null && !ReloadState.IsServer)
		{
			if (flag)
			{
				ClientMirror.OnSelfReload(val, args.Stations);
			}
			else
			{
				ClientMirror.OnBaseRearm(val, S);
			}
		}
	}

	private static Exception RpcRearmFinalizer(Unit __instance, RearmEventArgs args, Exception __exception)
	{
		if (S.Enabled.Value && IsSelf(args.Rearmer, __instance) && SelfRearmDepth > 0)
		{
			SelfRearmDepth--;
		}
		return __exception;
	}

	private static bool ReportTextPrefix()
	{
		if (SelfRearmDepth > 0)
		{
			return !S.HideSelfRearmMessages.Value;
		}
		return true;
	}

	private static void ProcessRearmRequestPostfix(Unit unitToRearm, bool __result)
	{
		if (__result && S.Enabled.Value)
		{
			ServerReloader.OnBaseRearm(unitToRearm, S);
		}
	}

	private static void RegisterCountermeasurePostfix(Countermeasure countermeasure)
	{
		ReloadState.RegisterCountermeasure(countermeasure);
	}

	private static void DeregisterCountermeasurePostfix(Countermeasure countermeasure)
	{
		ReloadState.DeregisterCountermeasure(countermeasure);
	}

	// Vanilla WeaponStation.Rearm only treats MountedMissile per-round; MountedJATO falls into the else branch,
	// which calls Rearm() on EVERY mount (including unfired ones) and never decrements weaponIndex.
	private static bool WeaponStationRearmPrefix(WeaponStation __instance, int ammoToRearm, ref int ___weaponIndex)
	{
		if (__instance.Weapons == null || __instance.Weapons.Count == 0 || !(__instance.Weapons[0] is MountedJATO))
		{
			return true;
		}
		__instance.FullAmmo = 0;
		foreach (Weapon weapon in __instance.Weapons)
		{
			__instance.FullAmmo += weapon.GetFullAmmo();
		}
		int num = 0;
		for (int i = __instance.Weapons.Count - 1; i >= 0; i--)
		{
			if (__instance.Weapons[i].GetAmmoLoaded() != 1)
			{
				__instance.Weapons[i].Rearm(1, __instance);
				num++;
				___weaponIndex--;
				if (num >= ammoToRearm)
				{
					break;
				}
			}
		}
		___weaponIndex = Mathf.Max(___weaponIndex, 0);
		__instance.AccountAmmo();
		__instance.Reloading = false;
		__instance.Updated();
		return false;
	}

	// Vanilla MountedJATO.Rearm never checks `fired`, adds `fuelMass` (while Thrust subtracts `massPerRound`),
	// and unconditionally adds drag and RCS (which Thrust never removes). Guard unfired mounts and restore
	// only the exact massPerRound without stacking drag or RCS.
	private static bool MountedJatoRearmPrefix(MountedJATO __instance, ref bool ___fired, Hardpoint ___hardpoint, WeaponMount ___mount)
	{
		if (!___fired)
		{
			return false;
		}
		___fired = false;
		__instance.ammo = 1;
		if (___hardpoint != null && ___mount != null && ___mount.info != null)
		{
			___hardpoint.ModifyMass(___mount.info.massPerRound);
		}
		__instance.ReportReloading(reloading: false);
		return false;
	}
}
