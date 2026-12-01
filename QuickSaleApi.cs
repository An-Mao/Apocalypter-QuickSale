using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HutongGames.PlayMaker;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace QuickSale
{
    internal static class QuickSaleApi
    {
        private const string MerchantReworkGuid = "local.merchantrework";
        private static ManualLogSource log;
        private static ConfigEntry<bool> useMerchantReworkPrices;
        private static ConfigEntry<float> nativeBuyValueMultiplier;
        private static MethodInfo merchantReworkRowNameMethod;
        private static object merchantReworkInstance;
        private static bool merchantReworkPluginWarningLogged;
        private static bool merchantReworkApiWarningLogged;
        private static bool merchantReworkInvocationErrorLogged;
        private static bool missingNutsBalanceLogged;
        private static float nextMerchantReworkLookup;

        internal static void Initialize(
            ManualLogSource logger,
            ConfigEntry<bool> useMerchantPrices,
            ConfigEntry<float> fixedBuyValueMultiplier)
        {
            log = logger;
            useMerchantReworkPrices = useMerchantPrices;
            nativeBuyValueMultiplier = fixedBuyValueMultiplier;
        }

        internal static bool TryGetPayout(GameObject item, float fallbackMultiplier, out int payout)
        {
            payout = 0;
            if (item == null)
                return false;

            if (TryGetMerchantReworkPrice(item, out payout))
                return true;

            int sellValue;
            if (!TryGetSellValue(item, out sellValue) || fallbackMultiplier <= 0f)
                return false;

            payout = Mathf.Max(1, Mathf.RoundToInt(sellValue * fallbackMultiplier));
            return true;
        }

        internal static bool TryGetShopBasePrice(GameObject item, out int price)
        {
            return TryGetNativeBuyValue(item, out price);
        }

        internal static bool TryGetSellValue(GameObject item, out int sellValue)
        {
            return TryGetItemIntValue(item, "SellValue", out sellValue);
        }

        private static bool TryGetItemIntValue(GameObject item, string variableName, out int value)
        {
            value = 0;
            if (item == null)
                return false;

            PlayMakerFSM[] fsms = GetItemFsms(item);
            foreach (PlayMakerFSM fsm in fsms)
            {
                FsmInt itemValue = fsm.FsmVariables.FindFsmInt(variableName);
                if (itemValue != null && itemValue.Value > 0)
                {
                    value = itemValue.Value;
                    return true;
                }
            }

            return false;
        }

        private static bool TryGetNativeBuyValue(GameObject item, out int price)
        {
            price = 0;
            if (item == null)
                return false;

            PlayMakerFSM[] fsms = GetItemFsms(item);
            foreach (PlayMakerFSM fsm in fsms)
            {
                if (!string.Equals(fsm.FsmName, "Value", StringComparison.OrdinalIgnoreCase))
                    continue;

                float fixedMultiplier = nativeBuyValueMultiplier == null
                    ? 1.8f
                    : nativeBuyValueMultiplier.Value;
                if (TryCalculateNativeBuyValue(fsm, fixedMultiplier, out price))
                    return true;

                FsmInt buyValue = fsm.FsmVariables.FindFsmInt("BuyValue");
                if (buyValue != null && buyValue.Value > 0)
                {
                    price = buyValue.Value;
                    return true;
                }
            }

            return false;
        }

        private static bool TryCalculateNativeBuyValue(
            PlayMakerFSM valueFsm,
            float fixedMultiplier,
            out int price)
        {
            price = 0;
            if (valueFsm == null ||
                valueFsm.Fsm == null ||
                valueFsm.Fsm.States == null ||
                fixedMultiplier <= 0f ||
                float.IsNaN(fixedMultiplier) ||
                float.IsInfinity(fixedMultiplier))
                return false;

            foreach (FsmState state in valueFsm.Fsm.States)
            {
                if (state == null || state.Actions == null)
                    continue;

                float baseValue = 0f;
                string operation = null;
                string rounding = null;
                bool hasBaseValue = false;
                bool hasBuyMultiplierAction = false;
                bool hasBuyOperation = false;
                bool hasBuyConversion = false;

                foreach (FsmStateAction action in state.Actions)
                {
                    if (action == null)
                        continue;

                    string actionName = action.GetType().Name;
                    if (actionName == "SetFloatValue")
                    {
                        FsmFloat target = GetMemberValue(action, "floatVariable") as FsmFloat;
                        FsmFloat input = GetMemberValue(action, "floatValue") as FsmFloat;
                        if (target != null &&
                            string.Equals(target.Name, "BaseValue", StringComparison.OrdinalIgnoreCase) &&
                            TryGetActionFloatValue(valueFsm.Fsm, input, out baseValue))
                        {
                            hasBaseValue = true;
                        }
                    }
                    else if (actionName == "RandomFloat")
                    {
                        FsmFloat result = GetMemberValue(action, "storeResult") as FsmFloat;
                        if (result != null &&
                            string.Equals(result.Name, "Multiply", StringComparison.OrdinalIgnoreCase))
                        {
                            hasBuyMultiplierAction = true;
                        }
                    }
                    else if (actionName == "FloatOperator")
                    {
                        FsmFloat first = GetMemberValue(action, "float1") as FsmFloat;
                        FsmFloat second = GetMemberValue(action, "float2") as FsmFloat;
                        FsmFloat result = GetMemberValue(action, "storeResult") as FsmFloat;
                        if (first != null &&
                            second != null &&
                            result != null &&
                            string.Equals(first.Name, "BaseValue", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(second.Name, "Multiply", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(result.Name, "BuyValueFloat", StringComparison.OrdinalIgnoreCase))
                        {
                            object operatorValue = GetMemberValue(action, "operation");
                            operation = operatorValue == null ? null : operatorValue.ToString();
                            hasBuyOperation = !string.IsNullOrEmpty(operation);
                        }
                    }
                    else if (actionName == "ConvertFloatToInt")
                    {
                        FsmFloat input = GetMemberValue(action, "floatVariable") as FsmFloat;
                        FsmInt result = GetMemberValue(action, "intVariable") as FsmInt;
                        if (input != null &&
                            result != null &&
                            string.Equals(input.Name, "BuyValueFloat", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(result.Name, "BuyValue", StringComparison.OrdinalIgnoreCase))
                        {
                            object roundingValue = GetMemberValue(action, "rounding");
                            rounding = roundingValue == null ? null : roundingValue.ToString();
                            hasBuyConversion = !string.IsNullOrEmpty(rounding);
                        }
                    }
                }

                if (!hasBaseValue ||
                    !hasBuyMultiplierAction ||
                    !hasBuyOperation ||
                    !hasBuyConversion)
                    continue;

                float calculatedValue;
                if (!TryApplyFloatOperation(operation, baseValue, fixedMultiplier, out calculatedValue))
                    continue;

                if (float.IsNaN(calculatedValue) ||
                    float.IsInfinity(calculatedValue) ||
                    calculatedValue <= 0f ||
                    calculatedValue > int.MaxValue)
                    continue;

                switch (rounding)
                {
                    case "RoundDown":
                        price = Mathf.FloorToInt(calculatedValue);
                        break;
                    case "RoundUp":
                        price = Mathf.CeilToInt(calculatedValue);
                        break;
                    case "Nearest":
                        price = Mathf.RoundToInt(calculatedValue);
                        break;
                    default:
                        continue;
                }

                if (price > 0)
                    return true;
            }

            return false;
        }

        private static bool TryGetActionFloatValue(Fsm fsm, FsmFloat parameter, out float value)
        {
            value = 0f;
            if (parameter == null)
                return false;

            if (parameter.UseVariable && !string.IsNullOrEmpty(parameter.Name))
            {
                FsmFloat variable = fsm.Variables == null
                    ? null
                    : fsm.Variables.FindFsmFloat(parameter.Name);
                if (variable == null && FsmVariables.GlobalVariables != null)
                    variable = FsmVariables.GlobalVariables.FindFsmFloat(parameter.Name);

                if (variable != null &&
                    !float.IsNaN(variable.Value) &&
                    !float.IsInfinity(variable.Value) &&
                    variable.Value != 0f)
                {
                    value = variable.Value;
                    return true;
                }
            }

            value = parameter.Value;
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static bool TryApplyFloatOperation(
            string operation,
            float first,
            float second,
            out float result)
        {
            result = 0f;
            switch (operation)
            {
                case "Add":
                    result = first + second;
                    break;
                case "Subtract":
                    result = first - second;
                    break;
                case "Multiply":
                    result = first * second;
                    break;
                case "Divide":
                    if (second == 0f)
                        return false;
                    result = first / second;
                    break;
                case "Min":
                    result = Mathf.Min(first, second);
                    break;
                case "Max":
                    result = Mathf.Max(first, second);
                    break;
                case "Modulus":
                    if (second == 0f)
                        return false;
                    result = first % second;
                    break;
                default:
                    return false;
            }

            return !float.IsNaN(result) && !float.IsInfinity(result);
        }

        private static PlayMakerFSM[] GetItemFsms(GameObject item)
        {
            return item.GetComponentsInChildren<PlayMakerFSM>(true)
                .Concat(item.GetComponentsInParent<PlayMakerFSM>(true))
                .Where(fsm => fsm != null)
                .ToArray();
        }

        internal static bool TryGetAmmoReserve(
            GameObject ammoItem,
            out FsmInt reserve,
            out FsmInt capacity,
            out string error)
        {
            reserve = null;
            capacity = null;
            error = null;

            GameObject gameManager = GameObject.Find("__GameManager__");
            PlayMakerFSM ammoFsm = FindFsm(gameManager, "Ammo");
            if (ammoFsm == null)
            {
                error = "The game's __GameManager__/Ammo FSM was not found.";
                return false;
            }

            string reserveVariableName = GetAmmoReserveVariableName(ammoItem);
            if (string.IsNullOrEmpty(reserveVariableName))
            {
                error = "Could not map '" + GetItemLabel(ammoItem) + "' to a player-ammo variable.";
                return false;
            }

            reserve = ammoFsm.FsmVariables.FindFsmInt(reserveVariableName);
            capacity = ammoFsm.FsmVariables.FindFsmInt(reserveVariableName + "_capacity");
            if (reserve != null && capacity != null)
                return true;

            string[] intVariables = (ammoFsm.FsmVariables.IntVariables ?? new FsmInt[0])
                .Where(variable => variable != null)
                .Select(variable => variable.Name + "=" + variable.Value)
                .ToArray();
            reserve = null;
            capacity = null;
            error =
                "__GameManager__/Ammo does not expose both " + reserveVariableName + " and " +
                reserveVariableName + "_capacity. " +
                "Available variables: " + string.Join(", ", intVariables) +
                "; item: " + GetItemLabel(ammoItem);
            return false;
        }

        private static string GetAmmoReserveVariableName(GameObject ammoItem)
        {
            string label = GetItemLabel(ammoItem);
            string normalized = new string(
                (label ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

            if (normalized.Contains("22caliber"))
                return "ammo_22caliber";
            if (normalized.Contains("20gauge"))
                return "ammo_20gauge";
            if (normalized.Contains("12gauge"))
                return "ammo_12gauge";
            if (normalized.Contains("762"))
                return "ammo_762";
            if (normalized.Contains("556"))
                return "ammo_556";
            if (normalized.Contains("3006"))
                return "ammo_3006";
            if (normalized.Contains("9mm"))
                return "ammo_9mm";
            if (normalized.Contains("arrow"))
                return "ammo_arrow";
            if (normalized.Contains("grenade"))
                return "ammo_grenade";
            if (normalized.Contains("battery"))
                return "ammo_battery";

            return null;
        }

        internal static bool TryGetMerchantReworkPrice(GameObject item, out int price)
        {
            price = 0;
            if (item == null || useMerchantReworkPrices == null || !useMerchantReworkPrices.Value)
                return false;

            if (merchantReworkRowNameMethod == null)
            {
                if (Time.unscaledTime < nextMerchantReworkLookup)
                    return false;

                nextMerchantReworkLookup = Time.unscaledTime + 2f;
                BaseUnityPlugin pluginInstance = FindMerchantReworkPlugin();
                if (ReferenceEquals(pluginInstance, null))
                {
                    if (!merchantReworkPluginWarningLogged)
                    {
                        merchantReworkPluginWarningLogged = true;
                        log.LogWarning("Merchant Rework is not loaded; QuickSale will use base item prices.");
                    }

                    return false;
                }

                merchantReworkRowNameMethod = pluginInstance.GetType().GetMethod(
                    "RowNameFor",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(GameObject), typeof(int).MakeByRefType() },
                    null);
                if (merchantReworkRowNameMethod == null)
                {
                    if (!merchantReworkApiWarningLogged)
                    {
                        merchantReworkApiWarningLogged = true;
                        log.LogWarning(
                            "Merchant Rework is loaded but its RowNameFor price method was not found; " +
                            "QuickSale will use base item prices.");
                    }

                    return false;
                }

                merchantReworkInstance = pluginInstance;
            }

            if (ReferenceEquals(merchantReworkInstance, null))
                return false;

            foreach (GameObject candidate in GetMerchantPriceCandidates(item))
            {
                object[] arguments = { candidate, 0 };
                try
                {
                    string rowName = merchantReworkRowNameMethod.Invoke(merchantReworkInstance, arguments) as string;
                    int merchantPrice = (int)arguments[1];
                    if (string.IsNullOrEmpty(rowName) || merchantPrice <= 0)
                        continue;

                    price = merchantPrice;
                    return true;
                }
                catch (TargetInvocationException exception)
                {
                    if (!merchantReworkInvocationErrorLogged)
                    {
                        merchantReworkInvocationErrorLogged = true;
                        log.LogError(
                            "Merchant Rework price lookup failed; QuickSale will use SellValue instead. " +
                            (exception.InnerException ?? exception));
                    }

                    return false;
                }
                catch (ArgumentException exception)
                {
                    if (!merchantReworkInvocationErrorLogged)
                    {
                        merchantReworkInvocationErrorLogged = true;
                        log.LogError(
                            "Merchant Rework price lookup has an incompatible method signature; " +
                            "QuickSale will use SellValue instead. " + exception);
                    }

                    return false;
                }
            }

            return false;
        }

        internal static FsmInt FindNutsBalance(string variableName)
        {
            FsmVariables globals = FsmVariables.GlobalVariables;
            if (globals == null || globals.IntVariables == null)
                return null;

            string requestedName = variableName == null ? "" : variableName.Trim();
            if (!string.IsNullOrEmpty(requestedName))
            {
                FsmInt configuredBalance = globals.IntVariables.FirstOrDefault(
                    variable => variable != null &&
                                string.Equals(variable.Name, requestedName, StringComparison.OrdinalIgnoreCase));
                if (configuredBalance != null)
                    return configuredBalance;
            }

            FsmInt[] candidates = globals.IntVariables
                .Where(variable =>
                    variable != null &&
                    !string.IsNullOrEmpty(variable.Name) &&
                    variable.Name.IndexOf("nut", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToArray();
            if (candidates.Length == 1)
                return candidates[0];

            FsmInt moneyBalance = globals.IntVariables.FirstOrDefault(
                variable => variable != null &&
                            string.Equals(variable.Name, "Money", StringComparison.OrdinalIgnoreCase));
            if (moneyBalance != null)
                return moneyBalance;

            if (!missingNutsBalanceLogged)
            {
                missingNutsBalanceLogged = true;
                string names = string.Join(
                    ", ",
                    globals.IntVariables
                        .Where(variable => variable != null)
                        .Select(variable => variable.Name)
                        .ToArray());
                log.LogError(
                    "Could not find the player's Nuts global integer. Set General.NutsBalanceVariable to its name. " +
                    "Available global integers: " + names);
            }

            return null;
        }

        internal static string GetItemLabel(GameObject item)
        {
            if (item == null)
                return "item";

            string displayName = GetStringVariable(item, "ItemName", "ItemName");
            if (string.IsNullOrEmpty(displayName))
                displayName = GetStringVariable(item, "ItemName", "DisplayName");
            if (string.IsNullOrEmpty(displayName))
                displayName = GetDisplayNameFromVariables(item);
            if (!string.IsNullOrEmpty(displayName))
                return displayName;

            string fallback = item.name.Replace("(Clone)", "").Replace('_', ' ').Trim();
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(fallback.ToLowerInvariant());
        }

        internal static string GetItemId(GameObject item)
        {
            string id = GetStringVariable(item, "ID", "ID");
            if (string.IsNullOrEmpty(id))
                id = GetStringVariable(item, "ID", "ItemID");
            return id;
        }

        internal static string GetShopItemKey(GameObject item)
        {
            string itemId = GetItemId(item);
            string itemName = GetItemLabel(item);
            return (itemId ?? "").Trim().ToLowerInvariant() + "|" +
                   (itemName ?? "").Trim().ToLowerInvariant();
        }

        internal static int GetItemStackQuantity(GameObject item)
        {
            FsmInt stackQuantity = FindItemStackQuantityVariable(item);
            if (stackQuantity != null && stackQuantity.Value > 0)
                return stackQuantity.Value;

            if (item != null && string.Equals(GetItemId(item), "ammo", StringComparison.OrdinalIgnoreCase))
            {
                PlayMakerFSM ammoFsm = FindFsm(item, "Ammo");
                FsmInt ammoQuantity = ammoFsm == null
                    ? null
                    : ammoFsm.FsmVariables.FindFsmInt("ammo");
                if (ammoQuantity != null && ammoQuantity.Value > 0)
                    return ammoQuantity.Value;
            }

            return 1;
        }

        internal static bool SetItemStackQuantity(GameObject item, int quantity)
        {
            FsmInt stackQuantity = FindItemStackQuantityVariable(item);
            if (stackQuantity == null &&
                item != null &&
                string.Equals(GetItemId(item), "ammo", StringComparison.OrdinalIgnoreCase))
            {
                PlayMakerFSM ammoFsm = FindFsm(item, "Ammo");
                stackQuantity = ammoFsm == null
                    ? null
                    : ammoFsm.FsmVariables.FindFsmInt("ammo");
            }

            if (stackQuantity == null)
                return false;

            stackQuantity.Value = Mathf.Max(1, quantity);
            return true;
        }

        private static FsmInt FindItemStackQuantityVariable(GameObject item)
        {
            PlayMakerFSM quantityFsm = FindFsm(item, "Quantity");
            if (quantityFsm != null)
            {
                FsmInt quantity = FindStackQuantityVariable(quantityFsm);
                if (quantity != null)
                    return quantity;
            }

            PlayMakerFSM[] fsms = item == null
                ? new PlayMakerFSM[0]
                : item.GetComponentsInChildren<PlayMakerFSM>(true);
            foreach (PlayMakerFSM fsm in fsms)
            {
                if (fsm == null || fsm.FsmName == "Quantity")
                    continue;

                FsmInt quantity = fsm.FsmVariables.FindFsmInt("PCS") ??
                                  fsm.FsmVariables.FindFsmInt("Pcs") ??
                                  fsm.FsmVariables.FindFsmInt("pcs");
                if (quantity != null)
                    return quantity;
            }

            return null;
        }

        private static FsmInt FindStackQuantityVariable(PlayMakerFSM fsm)
        {
            return fsm.FsmVariables.FindFsmInt("Quantity") ??
                   fsm.FsmVariables.FindFsmInt("quantity") ??
                   fsm.FsmVariables.FindFsmInt("PCS") ??
                   fsm.FsmVariables.FindFsmInt("Pcs") ??
                   fsm.FsmVariables.FindFsmInt("pcs");
        }

        internal static bool HasItemMarker(GameObject item)
        {
            PlayMakerFSM[] fsms = item.GetComponents<PlayMakerFSM>();
            foreach (PlayMakerFSM fsm in fsms)
            {
                if (fsm == null)
                    continue;

                if (fsm.FsmName == "ID" || fsm.FsmName == "ItemName")
                    return true;

                FsmInt sellValue = fsm.FsmVariables.FindFsmInt("SellValue");
                if (sellValue != null && sellValue.Value > 0)
                    return true;
            }

            return false;
        }

        internal static List<GameObject> GetAmmoItemCandidates()
        {
            List<GameObject> assetCandidates = new List<GameObject>();
            List<GameObject> sceneCandidates = new List<GameObject>();
            HashSet<int> seen = new HashSet<int>();
            PlayMakerFSM[] ammoFsms = Resources.FindObjectsOfTypeAll<PlayMakerFSM>()
                .Where(fsm =>
                    fsm != null &&
                    string.Equals(fsm.FsmName, "Ammo", StringComparison.OrdinalIgnoreCase) &&
                    fsm.FsmVariables.FindFsmInt("ammo") != null &&
                    fsm.FsmVariables.FindFsmInt("ammo_player") != null)
                .ToArray();

            foreach (PlayMakerFSM ammoFsm in ammoFsms)
            {
                GameObject itemRoot = FindItemRoot(ammoFsm.gameObject) ?? ammoFsm.gameObject;
                if (!IsAmmoProduct(itemRoot))
                    continue;

                AddCandidate(
                    itemRoot,
                    itemRoot.scene.IsValid() ? sceneCandidates : assetCandidates,
                    seen);
            }

            List<GameObject> candidates = new List<GameObject>(
                assetCandidates.Count + sceneCandidates.Count);
            candidates.AddRange(assetCandidates);
            candidates.AddRange(sceneCandidates);
            string[] sample = candidates
                .Take(30)
                .Select(item => "[" + GetItemId(item) + "] " + GetItemLabel(item))
                .ToArray();
            log.LogInfo(
                "Ammo FSM scan found " + ammoFsms.Length + " matching objects: " +
                assetCandidates.Count + " assets, " + sceneCandidates.Count +
                " scene objects, " + candidates.Count + " unique candidates. Items: " +
                (sample.Length == 0 ? "<none>" : string.Join(" | ", sample)));
            return candidates;
        }

        internal static List<GameObject> GetPlayerPanelAmmoCandidates()
        {
            List<GameObject> panelRoots = new List<GameObject>();
            HashSet<int> seenPanelRoots = new HashSet<int>();
            GameObject[] loadedObjects = Resources.FindObjectsOfTypeAll<GameObject>();
            foreach (GameObject loadedObject in loadedObjects)
            {
                if (loadedObject != null && IsPlayerSheetName(loadedObject.name))
                    AddPlayerSheetRoot(loadedObject.transform, panelRoots, seenPanelRoots);
            }

            foreach (TMP_Text text in Resources.FindObjectsOfTypeAll<TMP_Text>())
            {
                if (text != null && IsPlayerSheetLabel(text.text))
                    AddPlayerSheetRoot(text.transform.parent ?? text.transform, panelRoots, seenPanelRoots);
            }

            foreach (Text text in Resources.FindObjectsOfTypeAll<Text>())
            {
                if (text != null && IsPlayerSheetLabel(text.text))
                    AddPlayerSheetRoot(text.transform.parent ?? text.transform, panelRoots, seenPanelRoots);
            }

            foreach (PlayMakerFSM fsm in Resources.FindObjectsOfTypeAll<PlayMakerFSM>())
            {
                if (fsm != null && IsPlayerSheetName(fsm.FsmName))
                    AddPlayerSheetRoot(fsm.transform, panelRoots, seenPanelRoots);
            }

            List<GameObject> candidates = new List<GameObject>();
            HashSet<int> seenCandidates = new HashSet<int>();
            foreach (GameObject panelRoot in panelRoots)
            {
                foreach (Transform child in panelRoot.GetComponentsInChildren<Transform>(true))
                    AddPlayerPanelAmmoCandidate(child.gameObject, candidates, seenCandidates);

                PlayMakerFSM[] panelFsms = panelRoot.GetComponentsInChildren<PlayMakerFSM>(true);
                foreach (PlayMakerFSM fsm in panelFsms)
                {
                    if (fsm == null || fsm.FsmVariables == null)
                        continue;

                    FsmGameObject[] gameObjectVariables = fsm.FsmVariables.GameObjectVariables;
                    if (gameObjectVariables != null)
                    {
                        foreach (FsmGameObject variable in gameObjectVariables)
                        {
                            if (variable != null)
                                AddPlayerPanelAmmoCandidate(variable.Value, candidates, seenCandidates);
                        }
                    }

                    FsmObject[] objectVariables = fsm.FsmVariables.ObjectVariables;
                    if (objectVariables != null)
                    {
                        foreach (FsmObject variable in objectVariables)
                        {
                            if (variable != null)
                                AddPlayerPanelAmmoCandidate(variable.Value as GameObject, candidates, seenCandidates);
                        }

                        FsmArray[] arrayVariables = fsm.FsmVariables.ArrayVariables;
                        if (arrayVariables != null)
                        {
                            foreach (FsmArray variable in arrayVariables)
                            {
                                if (variable == null)
                                    continue;

                                object values = GetMemberValue(variable, "Values");
                                AddPlayerPanelAmmoReferences(values, candidates, seenCandidates);
                            }
                        }
                    }

                    Component[] panelComponents = panelRoot.GetComponentsInChildren<Component>(true);
                    foreach (Component component in panelComponents)
                    {
                        if (component == null || component.GetType().Name != "PlayMakerArrayListProxy")
                            continue;

                        IEnumerable values = GetArrayListProxyValues(component);
                        AddPlayerPanelAmmoReferences(values, candidates, seenCandidates);
                    }
                }
            }

            string[] rootNames = panelRoots
                .Select(root => root.name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToArray();
            string[] candidateNames = candidates
                .Select(item => "[" + GetItemId(item) + "] " + GetItemLabel(item))
                .Take(30)
                .ToArray();
            log.LogInfo(
                "Player-sheet ammo scan found " + panelRoots.Count + " panel roots and " +
                candidates.Count + " unique ammo objects. Roots: " +
                (rootNames.Length == 0 ? "<none>" : string.Join(" | ", rootNames)) +
                ". Items: " + (candidateNames.Length == 0 ? "<none>" : string.Join(" | ", candidateNames)));
            if (candidates.Count == 0)
            {
                string[] rootDetails = panelRoots
                    .Take(10)
                    .Select(root =>
                    {
                        string[] fsmNames = root.GetComponentsInChildren<PlayMakerFSM>(true)
                            .Where(fsm => fsm != null)
                            .Select(fsm => fsm.FsmName)
                            .Where(name => !string.IsNullOrEmpty(name))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .Take(20)
                            .ToArray();
                        string[] childNames = root.GetComponentsInChildren<Transform>(true)
                            .Select(child => child.name)
                            .Where(name => !string.IsNullOrEmpty(name))
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .Take(20)
                            .ToArray();
                        return root.name + " {FSMs: " + string.Join(", ", fsmNames) +
                               "; objects: " + string.Join(", ", childNames) + "}";
                    })
                    .ToArray();
                log.LogWarning(
                    "No ammo objects were found in the player-sheet scan. Panel structure: " +
                    string.Join(" | ", rootDetails));
                string[] ammoFsmDetails = Resources.FindObjectsOfTypeAll<PlayMakerFSM>()
                    .Where(fsm => fsm != null &&
                                  (string.Equals(fsm.FsmName, "Ammo", StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(fsm.FsmName, "PlayerSheet", StringComparison.OrdinalIgnoreCase)))
                    .Select(DescribeAmmoFsm)
                    .Take(20)
                    .ToArray();
                log.LogInfo(
                    "Player-sheet ammo FSM data: " +
                    (ammoFsmDetails.Length == 0 ? "<none>" : string.Join(" | ", ammoFsmDetails)));
            }

            return candidates;
        }

        private static string DescribeAmmoFsm(PlayMakerFSM fsm)
        {
            FsmVariables variables = fsm.FsmVariables;
            string[] ints = (variables.IntVariables ?? new FsmInt[0])
                .Where(variable => variable != null)
                .Select(variable => variable.Name + "=" + variable.Value)
                .Take(40)
                .ToArray();
            string[] strings = (variables.StringVariables ?? new FsmString[0])
                .Where(variable => variable != null)
                .Select(variable => variable.Name + "=\"" + variable.Value + "\"")
                .Take(40)
                .ToArray();
            string[] gameObjects = (variables.GameObjectVariables ?? new FsmGameObject[0])
                .Where(variable => variable != null)
                .Select(variable => variable.Name + "=" +
                                    (variable.Value == null ? "<null>" : variable.Value.name))
                .Take(40)
                .ToArray();
            string[] arrays = (variables.ArrayVariables ?? new FsmArray[0])
                .Where(variable => variable != null)
                .Select(variable =>
                {
                    object values = GetMemberValue(variable, "Values");
                    IEnumerable items = values as IEnumerable;
                    string[] samples = items == null
                        ? new string[0]
                        : items.Cast<object>()
                            .Select(value =>
                            {
                                GameObject gameObject = value as GameObject;
                                return gameObject == null ? Convert.ToString(value) : gameObject.name;
                            })
                            .Take(12)
                            .ToArray();
                    return variable.Name + "=[" + string.Join(", ", samples) + "]";
                })
                .Take(20)
                .ToArray();

            return fsm.gameObject.name + "/" + fsm.FsmName +
                   " {ints: " + string.Join(", ", ints) +
                   "; strings: " + string.Join(", ", strings) +
                   "; objects: " + string.Join(", ", gameObjects) +
                   "; arrays: " + string.Join(", ", arrays) + "}";
        }

        private static IEnumerable GetArrayListProxyValues(Component proxy)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (FieldInfo field in proxy.GetType().GetFields(flags))
            {
                if (!string.Equals(field.Name, "arrayList", StringComparison.OrdinalIgnoreCase) &&
                    !typeof(IEnumerable).IsAssignableFrom(field.FieldType))
                    continue;

                object value = field.GetValue(proxy);
                IEnumerable values = value as IEnumerable;
                if (values != null && !(value is string))
                    return values;
            }

            PropertyInfo property = proxy.GetType().GetProperty("arrayList", flags);
            if (property != null)
            {
                object value = property.GetValue(proxy, null);
                IEnumerable values = value as IEnumerable;
                if (values != null && !(value is string))
                    return values;
            }

            return null;
        }

        private static object GetMemberValue(object owner, string memberName)
        {
            if (owner == null)
                return null;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type ownerType = owner.GetType();
            PropertyInfo property = ownerType.GetProperty(memberName, flags);
            if (property != null)
                return property.GetValue(owner, null);

            FieldInfo field = ownerType.GetField(memberName, flags);
            return field == null ? null : field.GetValue(owner);
        }

        private static void AddPlayerPanelAmmoReferences(
            object values,
            List<GameObject> candidates,
            HashSet<int> seen)
        {
            if (values == null || values is string)
                return;

            IEnumerable references = values as IEnumerable;
            if (references == null)
            {
                AddPlayerPanelAmmoCandidate(values as GameObject, candidates, seen);
                return;
            }

            foreach (object value in references)
                AddPlayerPanelAmmoCandidate(value as GameObject, candidates, seen);
        }

        private static void AddPlayerSheetRoot(
            Transform source,
            List<GameObject> roots,
            HashSet<int> seen)
        {
            if (source == null)
                return;

            Transform panelRoot = source;
            bool matchedName = false;
            for (Transform current = source; current != null; current = current.parent)
            {
                if (IsPlayerSheetName(current.name))
                {
                    panelRoot = current;
                    matchedName = true;
                    break;
                }
            }

            if (!matchedName)
                panelRoot = source.root;

            AddCandidate(panelRoot.gameObject, roots, seen);
            if (matchedName && panelRoot.childCount == 0 && panelRoot.parent != null)
                AddCandidate(panelRoot.parent.gameObject, roots, seen);
        }

        private static bool IsPlayerSheetName(string value)
        {
            string normalized = NormalizePanelName(value);
            return normalized.Contains("playersheet") ||
                   normalized.Contains("playerpanel") ||
                   normalized.Contains("玩家面板") ||
                   normalized.Contains("玩家信息");
        }

        private static bool IsPlayerSheetLabel(string value)
        {
            string normalized = NormalizePanelName(value);
            return normalized.Contains("playersheet") ||
                   normalized.Contains("玩家面板") ||
                   normalized.Contains("玩家信息");
        }

        private static string NormalizePanelName(string value)
        {
            return new string((value ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        }

        private static void AddPlayerPanelAmmoCandidate(
            GameObject candidate,
            List<GameObject> candidates,
            HashSet<int> seen)
        {
            if (candidate == null)
                return;

            GameObject itemRoot = FindItemRoot(candidate);
            if (itemRoot == null &&
                (HasItemMarker(candidate) || FindFsm(candidate, "Ammo") != null))
                itemRoot = candidate;
            if (itemRoot != null && IsAmmoProduct(itemRoot))
                AddCandidate(itemRoot, candidates, seen);
        }

        internal static bool IsAmmoProduct(GameObject item)
        {
            if (item == null)
                return false;

            string searchable = (GetItemLabel(item) + " " + item.name).ToLowerInvariant();
            if (searchable.Contains("capacity") || searchable.Contains("upgrade"))
                return false;
            if (string.Equals(GetItemId(item), "ammo", StringComparison.OrdinalIgnoreCase))
                return true;

            PlayMakerFSM ammoFsm = FindFsm(item, "Ammo");
            if (ammoFsm != null && ammoFsm.FsmVariables.FindFsmInt("ammo") != null)
                return true;

            string[] ammoTerms =
            {
                "ammo", "ammunition", "bullet", "cartridge", "shell", "round",
                "grenade", "explosive", "dynamite", "bomb", "mine", "molotov",
                "rocket", "ied", "c4", "arrow", "子弹", "弹药", "手雷", "炸弹",
                "地雷", "炸药", "燃烧瓶", "火箭", "箭矢"
            };
            return ammoTerms.Any(searchable.Contains);
        }

        internal static GameObject CreateSceneItemTemplate(GameObject item, Transform templateRoot)
        {
            if (item == null || templateRoot == null || !item.scene.IsValid())
                return null;
            if (templateRoot.gameObject.activeInHierarchy)
                throw new InvalidOperationException("The shop template root must remain inactive while copying scene items.");

            GameObject template = null;
            bool preserved = false;
            try
            {
                template = UnityEngine.Object.Instantiate(item, templateRoot, true);
                template.name = item.name;
                template.SetActive(false);
                preserved = true;
                return template;
            }
            finally
            {
                if (!preserved && template != null)
                    UnityEngine.Object.Destroy(template);
            }
        }

        internal static PlayMakerFSM FindFsm(GameObject owner, string fsmName)
        {
            if (owner == null)
                return null;

            PlayMakerFSM[] fsms = owner.GetComponentsInChildren<PlayMakerFSM>(true);
            foreach (PlayMakerFSM fsm in fsms)
            {
                if (fsm != null && fsm.FsmName == fsmName)
                    return fsm;
            }

            fsms = owner.GetComponentsInParent<PlayMakerFSM>(true);
            foreach (PlayMakerFSM fsm in fsms)
            {
                if (fsm != null && fsm.FsmName == fsmName)
                    return fsm;
            }

            return null;
        }

        internal static void ApplyDropPhysics(GameObject drop, Vector3 forward)
        {
            drop.transform.SetParent(null, true);
            Rigidbody[] bodies = drop.GetComponentsInChildren<Rigidbody>(true);
            foreach (Rigidbody body in bodies)
            {
                body.isKinematic = false;
                body.useGravity = true;
                body.velocity = forward * 1.5f + Vector3.up * 0.8f;
            }
        }

        private static BaseUnityPlugin FindMerchantReworkPlugin()
        {
            PluginInfo pluginInfo;
            return Chainloader.PluginInfos.TryGetValue(MerchantReworkGuid, out pluginInfo) &&
                   pluginInfo != null
                ? pluginInfo.Instance
                : null;
        }

        private static GameObject FindItemRoot(GameObject item)
        {
            if (item == null)
                return null;

            Transform current = item.transform;
            while (current != null)
            {
                if (FindFsm(current.gameObject, "ID") != null)
                    return current.gameObject;
                if (current.name == "MapMagic")
                    return null;
                current = current.parent;
            }

            return null;
        }

        private static void AddCandidate(GameObject item, List<GameObject> candidates, HashSet<int> seen)
        {
            if (item != null && seen.Add(item.GetInstanceID()))
                candidates.Add(item);
        }

        private static string GetStringVariable(GameObject item, string fsmName, string variableName)
        {
            PlayMakerFSM fsm = FindFsm(item, fsmName);
            FsmString value = fsm == null ? null : fsm.FsmVariables.FindFsmString(variableName);
            return value == null ? null : value.Value;
        }

        private static string GetDisplayNameFromVariables(GameObject item)
        {
            IEnumerable<PlayMakerFSM> fsms = item.GetComponentsInChildren<PlayMakerFSM>(true)
                .Concat(item.GetComponentsInParent<PlayMakerFSM>(true));
            string[] nameVariables = { "DisplayName", "ItemName", "Name" };
            foreach (PlayMakerFSM fsm in fsms)
            {
                if (fsm == null || fsm.FsmName == "ID")
                    continue;

                foreach (string variableName in nameVariables)
                {
                    FsmString value = fsm.FsmVariables.FindFsmString(variableName);
                    if (value != null && !string.IsNullOrWhiteSpace(value.Value))
                        return value.Value;
                }
            }

            return null;
        }

        private static IEnumerable<GameObject> GetMerchantPriceCandidates(GameObject item)
        {
            HashSet<GameObject> seen = new HashSet<GameObject>();
            foreach (Transform transform in item.GetComponentsInParent<Transform>(true))
            {
                if (seen.Add(transform.gameObject))
                    yield return transform.gameObject;
            }

            foreach (Transform transform in item.GetComponentsInChildren<Transform>(true))
            {
                if (seen.Add(transform.gameObject))
                    yield return transform.gameObject;
            }
        }
    }
}
