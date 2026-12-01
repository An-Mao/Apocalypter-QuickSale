using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx;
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
    [BepInPlugin(PluginGuid, "QuickSale", "1.0.0")]
    public sealed class QuickSalePlugin : BaseUnityPlugin
    {
        private const string PluginGuid = "dev.anye.apocalypter.quick_sale";
        private const string LegacyPluginGuid = "local.quicksale";
        private const string PromptObjectName = "QuickSalePrompt";

        private ConfigEntry<KeyCode> sellKey;
        private ConfigEntry<KeyCode> shopKey;
        private ConfigEntry<string> nutsBalanceVariable;
        private static ManualLogSource log;
        private static ConfigEntry<bool> useMerchantReworkPrices;
        private static ConfigEntry<float> fallbackSellMultiplier;
        private static ConfigEntry<float> nativeBuyValueMultiplier;
        private Harmony harmony;
        private PlayMakerFSM grabFsm;
        private GameObject currencyPrefab;
        private Graphic prompt;
        private Graphic promptReference;
        private QuickSaleShop shop;
        private bool missingCurrencyLogged;
        private bool craftingPatchAttempted;
        private float nextPlayerLookup;
        private float nextPromptLookup;
        private float nextCraftingPatchLookup;

        private void Awake()
        {
            MigrateLegacyConfig();
            log = Logger;
            sellKey = Config.Bind("General", "SellKey", KeyCode.C, "Key used to sell the held item.");
            shopKey = Config.Bind("General", "ShopKey", KeyCode.I, "Key used to open the QuickSale shop.");
            nutsBalanceVariable = Config.Bind(
                "General",
                "NutsBalanceVariable",
                "Money",
                "PlayMaker global integer holding the player's Nuts (Money in the base game).");
            Config.Bind("General", "Apocasetter", true, "Show QuickSale in the Apocasetter Mods menu.");
            useMerchantReworkPrices = Config.Bind(
                "Pricing",
                "UseMerchantReworkPrices",
                true,
                "Use Merchant Rework's price when selling held items, if that plugin is installed.");
            fallbackSellMultiplier = Config.Bind(
                "Pricing",
                "FallbackSellMultiplier",
                0.8f,
                new ConfigDescription(
                    "Multiplier used for SellValue when Merchant Rework does not provide a price.",
                    new AcceptableValueRange<float>(0f, 2f)));
            nativeBuyValueMultiplier = Config.Bind(
                "Pricing",
                "NativeBuyValueMultiplier",
                1.8f,
                new ConfigDescription(
                    "Fixed multiplier used for native ammo BuyValue instead of the game's random multiplier.",
                    new AcceptableValueRange<float>(0.1f, 5f)));
            QuickSaleApi.Initialize(Logger, useMerchantReworkPrices, nativeBuyValueMultiplier);
            harmony = new Harmony(PluginGuid);
            TryPatchCraftingPlugin();
            GameObject runnerObject = new GameObject("QuickSale.Runner");
            runnerObject.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(runnerObject);
            runnerObject.AddComponent<QuickSaleRunner>().Initialize(this);
            shop = runnerObject.AddComponent<QuickSaleShop>();
            shop.Initialize(shopKey, nutsBalanceVariable, Logger);
            log.LogInfo(
                "QuickSale loaded. Press " + shopKey.Value + " to open the shop; hold a sellable item and press " +
                sellKey.Value + " to sell it.");
        }

        private void MigrateLegacyConfig()
        {
            string legacyConfigPath = Path.Combine(Paths.ConfigPath, LegacyPluginGuid + ".cfg");
            string currentConfigPath = Config.ConfigFilePath;
            if (File.Exists(currentConfigPath) || !File.Exists(legacyConfigPath))
                return;

            try
            {
                File.Copy(legacyConfigPath, currentConfigPath);
                Config.Reload();
                Logger.LogInfo("Migrated settings from " + LegacyPluginGuid + ".cfg.");
            }
            catch (IOException exception)
            {
                Logger.LogError("Could not migrate the legacy QuickSale config: " + exception);
            }
            catch (UnauthorizedAccessException exception)
            {
                Logger.LogError("Could not migrate the legacy QuickSale config: " + exception);
            }
        }

        internal void Tick()
        {
            if (shop != null && shop.IsOpen)
                return;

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
                grabFsm = QuickSaleApi.FindFsm(playerCamera, "GrabItem");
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
            return QuickSaleApi.TryGetPayout(item, fallbackSellMultiplier.Value, out payout);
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
            string itemLabel = QuickSaleApi.GetItemLabel(heldItem);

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
                QuickSaleApi.ApplyDropPhysics(stackedDrop, forward);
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
                QuickSaleApi.ApplyDropPhysics(drops[i], forward);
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
                    ", ID FSM=" + (QuickSaleApi.FindFsm(prefabRoot, "ID") != null) + ")");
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
