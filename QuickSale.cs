using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using HutongGames.PlayMaker;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace QuickSale
{
    [BepInPlugin("local.quicksale", "QuickSale", "1.0.0")]
    public sealed class QuickSalePlugin : BaseUnityPlugin
    {
        private const string PromptObjectName = "QuickSalePrompt";
        private const string MerchantReworkGuid = "local.merchantrework";

        private ConfigEntry<KeyCode> sellKey;
        private static ManualLogSource log;
        private static ConfigEntry<bool> useMerchantReworkPrices;
        private static ConfigEntry<float> fallbackSellMultiplier;
        private static MethodInfo merchantReworkRowNameMethod;
        private static object merchantReworkInstance;
        private static bool merchantReworkPluginWarningLogged;
        private static bool merchantReworkApiWarningLogged;
        private static bool merchantReworkInvocationErrorLogged;
        private static bool merchantReworkPriceLogged;
        private static float nextMerchantReworkLookup;
        private Harmony harmony;
        private PlayMakerFSM grabFsm;
        private GameObject currencyPrefab;
        private Graphic prompt;
        private Graphic promptReference;
        private bool missingCurrencyLogged;
        private bool craftingPatchAttempted;
        private float nextPlayerLookup;
        private float nextPromptLookup;
        private float nextCraftingPatchLookup;

        private void Awake()
        {
            log = Logger;
            sellKey = Config.Bind("General", "SellKey", KeyCode.C, "Key used to sell the held item.");
            Config.Bind("General", "Apocasetter", true, "Show QuickSale in the Apocasetter Mods menu.");
            useMerchantReworkPrices = Config.Bind(
                "Pricing",
                "UseMerchantReworkPrices",
                true,
                "Use Merchant Rework's current merchant price when that plugin is installed.");
            fallbackSellMultiplier = Config.Bind(
                "Pricing",
                "FallbackSellMultiplier",
                0.8f,
                new ConfigDescription(
                    "Multiplier used for SellValue when Merchant Rework does not provide a price.",
                    new AcceptableValueRange<float>(0f, 2f)));
            harmony = new Harmony("local.quicksale");
            TryPatchCraftingPlugin();
            GameObject runnerObject = new GameObject("QuickSale.Runner");
            runnerObject.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(runnerObject);
            runnerObject.AddComponent<QuickSaleRunner>().Initialize(this);
            log.LogInfo("QuickSale loaded. Hold a sellable item and press " + sellKey.Value + " to sell it.");
        }

        internal void Tick()
        {
            if (!craftingPatchAttempted && Time.unscaledTime >= nextCraftingPatchLookup)
            {
                nextCraftingPatchLookup = Time.unscaledTime + 2f;
                TryPatchCraftingPlugin();
            }

            GameObject heldItem = GetHeldItem();
            int payout;
            bool canSell = TryGetPayout(heldItem, out payout);

            UpdatePrompt(canSell, payout);

            if (Input.GetKeyDown(sellKey.Value))
            {
                if (canSell && Time.timeScale > 0.001f)
                    SellHeldItem(heldItem, payout);
            }
        }

        private void OnDestroy()
        {
            if (harmony != null)
                harmony.UnpatchSelf();

            if (prompt != null)
                Destroy(prompt.gameObject);

        }

        private GameObject GetHeldItem()
        {
            if (Time.unscaledTime >= nextPlayerLookup)
            {
                nextPlayerLookup = Time.unscaledTime + 0.5f;
                GameObject playerCamera = GameObject.Find("PlayerCamera");
                grabFsm = FindFsm(playerCamera, "GrabItem");
            }

            if (grabFsm == null || !IsHoldingState(grabFsm.ActiveStateName))
                return null;

            FsmGameObject itemVariable = grabFsm.FsmVariables.FindFsmGameObject("Item");
            return itemVariable == null ? null : itemVariable.Value;
        }

        private static bool IsHoldingState(string state)
        {
            return state == "Grab" ||
                   state == "ItemInHand" ||
                   state == "Rotate" ||
                   state == "Forward" ||
                   state == "Backward";
        }

        private static bool TryGetPayout(GameObject item, out int payout)
        {
            payout = 0;
            if (item == null)
                return false;

            if (TryGetMerchantReworkPayout(item, out payout))
                return true;

            PlayMakerFSM[] fsms = item.GetComponentsInChildren<PlayMakerFSM>(true);
            foreach (PlayMakerFSM fsm in fsms)
            {
                if (fsm == null)
                    continue;

                FsmInt sellValue = fsm.FsmVariables.FindFsmInt("SellValue");
                if (TrySetPayout(sellValue, out payout))
                    return true;
            }

            fsms = item.GetComponentsInParent<PlayMakerFSM>(true);
            foreach (PlayMakerFSM fsm in fsms)
            {
                if (fsm == null)
                    continue;

                FsmInt sellValue = fsm.FsmVariables.FindFsmInt("SellValue");
                if (TrySetPayout(sellValue, out payout))
                    return true;
            }

            return false;
        }

        private static bool TryGetMerchantReworkPayout(GameObject item, out int payout)
        {
            payout = 0;
            if (useMerchantReworkPrices == null || !useMerchantReworkPrices.Value)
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
                        log.LogWarning(
                            "Merchant Rework pricing is enabled, but no loaded plugin exposing Merchant Rework's " +
                            "RowNameFor method was found; QuickSale will use SellValue instead. Loaded plugins: " +
                            DescribeLoadedPluginInstances());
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
                            "QuickSale will use SellValue instead.");
                    }

                    return false;
                }

                merchantReworkInstance = pluginInstance;
                log.LogInfo(
                    "QuickSale is using Merchant Rework merchant prices from " +
                    pluginInstance.GetType().FullName + ".");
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

                    payout = merchantPrice;
                    if (!merchantReworkPriceLogged)
                    {
                        merchantReworkPriceLogged = true;
                        log.LogInfo(
                            "Merchant Rework price found for " + candidate.name +
                            " (" + rowName + "): " + merchantPrice + " Nuts.");
                    }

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

        private static BaseUnityPlugin FindMerchantReworkPlugin()
        {
            #pragma warning disable CS0618
            BaseUnityPlugin loadedPlugin = Chainloader.Plugins.FirstOrDefault(
                IsMerchantReworkPlugin);
            #pragma warning restore CS0618
            if (loadedPlugin != null)
                return loadedPlugin;

            PluginInfo pluginInfo;
            if (Chainloader.PluginInfos.TryGetValue(MerchantReworkGuid, out pluginInfo) && pluginInfo != null)
            {
                BaseUnityPlugin pluginInstance = pluginInfo.Instance;
                // Unity's null operator hides destroyed components whose managed fields are still usable.
                if (!ReferenceEquals(pluginInstance, null) && IsMerchantReworkPlugin(pluginInstance))
                    return pluginInstance;
            }

            BaseUnityPlugin runnerOwner = FindMerchantReworkRunnerOwner();
            if (!ReferenceEquals(runnerOwner, null))
                return runnerOwner;

            return Resources.FindObjectsOfTypeAll<BaseUnityPlugin>()
                .FirstOrDefault(IsMerchantReworkPlugin);
        }

        private static BaseUnityPlugin FindMerchantReworkRunnerOwner()
        {
            Type pluginType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("MerchantRework.Plugin", false))
                .FirstOrDefault(type => type != null);
            if (pluginType == null)
                return null;

            Type runnerType = pluginType.GetNestedType("Runner", BindingFlags.Public | BindingFlags.NonPublic);
            FieldInfo ownerField = runnerType == null
                ? null
                : runnerType.GetField("Owner", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (runnerType == null || ownerField == null)
                return null;

            UnityEngine.Object[] runners = Resources.FindObjectsOfTypeAll(runnerType);
            foreach (UnityEngine.Object runner in runners)
            {
                if (ReferenceEquals(runner, null))
                    continue;

                BaseUnityPlugin owner = ownerField.GetValue(runner) as BaseUnityPlugin;
                if (!ReferenceEquals(owner, null) && IsMerchantReworkPlugin(owner))
                    return owner;
            }

            return null;
        }

        private static bool IsMerchantReworkPlugin(BaseUnityPlugin plugin)
        {
            if (ReferenceEquals(plugin, null))
                return false;

            Type pluginType = plugin.GetType();
            if (pluginType.FullName == "MerchantRework.Plugin")
                return true;

            MethodInfo rowNameMethod = pluginType.GetMethod(
                "RowNameFor",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(GameObject), typeof(int).MakeByRefType() },
                null);
            if (rowNameMethod != null)
                return true;

            return plugin.Info != null &&
                   plugin.Info.Metadata != null &&
                   plugin.Info.Metadata.GUID == MerchantReworkGuid;
        }

        private static string DescribeLoadedPluginInstances()
        {
            #pragma warning disable CS0618
            return string.Join(
                ", ",
                Chainloader.Plugins.Select(
                    plugin => plugin == null
                        ? "<null>"
                        : plugin.GetType().FullName + " [" +
                          (plugin.Info == null || plugin.Info.Metadata == null
                              ? "<no GUID>"
                              : plugin.Info.Metadata.GUID) + "]")
                    .ToArray());
            #pragma warning restore CS0618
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

        private static bool TrySetPayout(FsmInt sellValue, out int payout)
        {
            payout = 0;
            if (sellValue == null ||
                sellValue.Value <= 0 ||
                fallbackSellMultiplier.Value <= 0f)
                return false;

            payout = Mathf.Max(1, Mathf.RoundToInt(sellValue.Value * fallbackSellMultiplier.Value));
            return true;
        }

        private void SellHeldItem(GameObject heldItem, int payout)
        {
            GameObject prefab = FindCurrencyPrefab();
            if (prefab == null)
                return;

            GameObject playerCamera = GameObject.Find("PlayerCamera");
            if (playerCamera == null || heldItem == null)
                return;

            Vector3 dropPosition = playerCamera.transform.position +
                                   playerCamera.transform.forward * 0.8f -
                                   playerCamera.transform.up * 0.15f;
            GameObject[] drops;
            try
            {
                drops = CreateCurrencyDrops(prefab, payout, dropPosition, playerCamera.transform.forward);
            }
            catch (Exception exception)
            {
                log.LogError("Failed to create Nuts drops; the held item was not consumed: " + exception);
                return;
            }

            if (drops.Length == 0)
                return;

            PlayMakerFSM currentGrabFsm = grabFsm;
            FsmGameObject itemVariable = currentGrabFsm == null
                ? null
                : currentGrabFsm.FsmVariables.FindFsmGameObject("Item");
            string itemLabel = GetItemLabel(heldItem);

            if (currentGrabFsm != null)
            {
                FsmEvent[] events = currentGrabFsm.FsmEvents;
                FsmEvent dropEvent = events == null
                    ? null
                    : events.FirstOrDefault(
                        gameEvent => gameEvent != null &&
                                     gameEvent.Name != null &&
                                     gameEvent.Name.IndexOf("drop", StringComparison.OrdinalIgnoreCase) >= 0);
                if (dropEvent != null)
                    currentGrabFsm.SendEvent(dropEvent.Name);
            }

            if (itemVariable != null)
                itemVariable.Value = null;

            heldItem.transform.SetParent(null, true);
            Destroy(heldItem);
            log.LogInfo("Sold " + itemLabel + " for " + payout + " Nuts.");
        }

        private GameObject[] CreateCurrencyDrops(GameObject prefab, int amount, Vector3 position, Vector3 forward)
        {
            GameObject stackedDrop = Instantiate(prefab, position, Quaternion.identity);
            stackedDrop.SetActive(true);

            if (TrySetStackAmount(stackedDrop, amount))
            {
                ApplyDropPhysics(stackedDrop, forward);
                return new[] { stackedDrop };
            }

            Destroy(stackedDrop);
            log.LogWarning(
                "QuickSale found no stack-size variable on " + prefab.name +
                "; creating " + amount + " individual Nuts pickups.");
            GameObject[] drops = new GameObject[amount];
            for (int i = 0; i < amount; i++)
            {
                Vector3 scatter = new Vector3((i % 5 - 2) * 0.08f, (i % 3) * 0.04f, (i / 5) * 0.08f);
                drops[i] = Instantiate(prefab, position + scatter, Quaternion.identity);
                drops[i].SetActive(true);
                ApplyDropPhysics(drops[i], forward);
            }

            return drops;
        }

        private static bool TrySetStackAmount(GameObject pickup, int amount)
        {
            PlayMakerFSM[] fsms = pickup.GetComponentsInChildren<PlayMakerFSM>(true);
            string[] quantityNames = { "pcs", "Pcs", "PCS", "Quantity", "Amount", "Count", "nuts", "Nuts" };
            foreach (PlayMakerFSM fsm in fsms)
            {
                foreach (string variableName in quantityNames)
                {
                    FsmInt quantity = fsm.FsmVariables.FindFsmInt(variableName);
                    if (quantity == null)
                        continue;

                    quantity.Value = amount;
                    return true;
                }
            }

            return false;
        }

        private static void ApplyDropPhysics(GameObject drop, Vector3 forward)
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

        private GameObject FindCurrencyPrefab()
        {
            if (currencyPrefab != null)
                return currencyPrefab;

            GameObject[] objects = Resources.FindObjectsOfTypeAll<GameObject>()
                .Where(candidate =>
                    candidate != null &&
                    candidate.name.IndexOf("nuts", StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderBy(candidate =>
                    string.Equals(candidate.name, "nuts", StringComparison.OrdinalIgnoreCase)
                        ? 0
                        : candidate.name.StartsWith("nuts", StringComparison.OrdinalIgnoreCase)
                            ? 1
                            : 2)
                .ToArray();
            List<string> candidates = new List<string>();
            foreach (GameObject candidate in objects)
            {
                GameObject prefabRoot = candidate.transform.root.gameObject;
                if (prefabRoot == null)
                {
                    continue;
                }

                candidates.Add(
                    candidate.name + " (root=" + prefabRoot.name +
                    ", scenePrefab=" + !prefabRoot.scene.IsValid() +
                    ", ID FSM=" + (FindFsm(prefabRoot, "ID") != null) + ")");
                if (prefabRoot.scene.IsValid())
                {
                    continue;
                }

                currencyPrefab = prefabRoot;
                return currencyPrefab;
            }

            if (!missingCurrencyLogged)
            {
                string details = candidates.Count == 0
                    ? "<no object name contains 'nuts'>"
                    : string.Join("; ", candidates.Take(20).ToArray());
                log.LogError("Could not find a Nuts pickup prefab. Candidates: " + details);
                missingCurrencyLogged = true;
            }

            return null;
        }

        private void UpdatePrompt(bool visible, int payout)
        {
            if (prompt == null || promptReference == null)
            {
                if (Time.unscaledTime < nextPromptLookup)
                {
                    if (prompt != null)
                        prompt.gameObject.SetActive(visible);
                    return;
                }

                nextPromptLookup = Time.unscaledTime + 0.5f;
                promptReference = FindPromptReference();
                if (promptReference != null)
                    CreatePrompt(promptReference);
            }

            if (prompt == null)
                return;

            prompt.gameObject.SetActive(visible);
            if (!visible)
                return;

            string text = "按" + sellKey.Value + "快速出售 (" + payout + " nuts)";
            Text legacyText = prompt as Text;
            if (legacyText != null)
            {
                if (legacyText.text != text)
                    legacyText.text = text;
            }
            else
            {
                TMP_Text tmpText = prompt as TMP_Text;
                if (tmpText != null && tmpText.text != text)
                    tmpText.text = text;
            }

            PositionPrompt();
        }

        private Graphic FindPromptReference()
        {
            TMP_Text[] tmpTexts = Resources.FindObjectsOfTypeAll<TMP_Text>();
            foreach (TMP_Text candidate in tmpTexts)
            {
                if (IsPromptReference(candidate))
                    return candidate as Graphic;
            }

            Text[] legacyTexts = Resources.FindObjectsOfTypeAll<Text>();
            foreach (Text candidate in legacyTexts)
            {
                if (IsPromptReference(candidate))
                    return candidate;
            }

            return null;
        }

        private static bool IsPromptReference(Graphic candidate)
        {
            if (candidate == null || candidate.name != "ItemUse")
                return false;

            Scene scene = candidate.gameObject.scene;
            return scene.IsValid() &&
                   candidate.transform.parent != null &&
                   candidate.transform.parent.gameObject.activeInHierarchy &&
                   candidate.isActiveAndEnabled &&
                   candidate.transform.parent.GetComponentInParent<Canvas>() != null;
        }

        private void CreatePrompt(Graphic reference)
        {
            GameObject promptObject = new GameObject(PromptObjectName, typeof(RectTransform));
            promptObject.transform.SetParent(reference.transform.parent, false);
            promptObject.transform.SetAsLastSibling();

            RectTransform promptRect = (RectTransform)promptObject.transform;
            RectTransform referenceRect = reference.rectTransform;
            promptRect.anchorMin = referenceRect.anchorMin;
            promptRect.anchorMax = referenceRect.anchorMax;
            promptRect.pivot = referenceRect.pivot;
            promptRect.sizeDelta = referenceRect.sizeDelta;
            promptRect.localScale = referenceRect.localScale;
            promptRect.localRotation = referenceRect.localRotation;

            TMP_Text sourceTmp = reference as TMP_Text;
            if (sourceTmp != null)
            {
                TextMeshProUGUI label = promptObject.AddComponent<TextMeshProUGUI>();
                label.font = sourceTmp.font;
                label.fontSharedMaterial = sourceTmp.fontSharedMaterial;
                label.fontSize = sourceTmp.fontSize;
                label.fontStyle = sourceTmp.fontStyle;
                label.alignment = sourceTmp.alignment;
                label.color = sourceTmp.color;
                label.enableWordWrapping = false;
                label.raycastTarget = false;
                prompt = label;
            }
            else
            {
                Text sourceText = reference as Text;
                if (sourceText == null)
                {
                    Destroy(promptObject);
                    return;
                }

                Text label = promptObject.AddComponent<Text>();
                label.font = sourceText.font;
                label.fontSize = sourceText.fontSize;
                label.fontStyle = sourceText.fontStyle;
                label.alignment = sourceText.alignment;
                label.color = sourceText.color;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                label.raycastTarget = false;
                prompt = label;

                Shadow[] shadows = sourceText.GetComponents<Shadow>();
                foreach (Shadow shadow in shadows)
                {
                    Shadow copy = promptObject.AddComponent(shadow is Outline ? typeof(Outline) : typeof(Shadow)) as Shadow;
                    if (copy == null)
                        continue;

                    copy.effectColor = shadow.effectColor;
                    copy.effectDistance = shadow.effectDistance;
                    copy.useGraphicAlpha = shadow.useGraphicAlpha;
                }
            }

            promptReference = reference;
            prompt.gameObject.SetActive(false);
            PositionPrompt();
        }

        private void PositionPrompt()
        {
            if (prompt == null || promptReference == null)
                return;

            RectTransform sourceRect = promptReference.rectTransform;
            float sourceHeight = sourceRect.rect.height;
            TMP_Text sourceTmp = promptReference as TMP_Text;
            if (sourceTmp != null)
                sourceHeight = Mathf.Max(sourceHeight, sourceTmp.preferredHeight);
            else
            {
                Text sourceText = promptReference as Text;
                if (sourceText != null)
                    sourceHeight = Mathf.Max(sourceHeight, sourceText.preferredHeight);
            }

            prompt.rectTransform.anchoredPosition = sourceRect.anchoredPosition + Vector2.down * (sourceHeight + 2f);
        }

        private void TryPatchCraftingPlugin()
        {
            Type craftingType = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType("FirstAidCraftRunner", false))
                .FirstOrDefault(type => type != null);

            if (craftingType == null)
                return;

            craftingPatchAttempted = true;
            MethodInfo target = craftingType.GetMethod(
                "EvaluateHeldItem",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo prefix = typeof(QuickSalePlugin).GetMethod(
                nameof(SuppressCraftingForSaleableItem),
                BindingFlags.Static | BindingFlags.NonPublic);

            if (target == null || prefix == null)
            {
                log.LogWarning("Apocrafter was found, but its crafting input hook could not be installed.");
                return;
            }

            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            log.LogInfo("Apocrafter C-key crafting is suppressed while holding a quick-sale item.");
        }

        private static bool SuppressCraftingForSaleableItem(GameObject heldObject, bool craftPressed)
        {
            int ignoredPayout;
            return !craftPressed || !TryGetPayout(heldObject, out ignoredPayout);
        }

        private static string GetItemLabel(GameObject item)
        {
            if (item == null)
                return "item";

            PlayMakerFSM itemNameFsm = FindFsm(item, "ItemName");
            FsmString itemName = itemNameFsm == null
                ? null
                : itemNameFsm.FsmVariables.FindFsmString("ItemName");
            return itemName == null || string.IsNullOrEmpty(itemName.Value)
                ? item.name
                : itemName.Value;
        }

        private static PlayMakerFSM FindFsm(GameObject owner, string fsmName)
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
    }

    public sealed class QuickSaleRunner : MonoBehaviour
    {
        private QuickSalePlugin plugin;

        internal void Initialize(QuickSalePlugin owner)
        {
            plugin = owner;
        }

        private void Update()
        {
            if (!ReferenceEquals(plugin, null))
                plugin.Tick();
        }
    }
}
