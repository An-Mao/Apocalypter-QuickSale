using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HutongGames.PlayMaker;
using UnityEngine;
using UnityEngine.EventSystems;

namespace QuickSale
{
    internal sealed class QuickSaleShop : MonoBehaviour
    {
        private const float StorePriceMultiplier = 1.2f;
        private const int PreviewLayer = 31;
        private readonly List<StoreProduct> products = new List<StoreProduct>();
        private readonly List<EventSystem> mutedEventSystems = new List<EventSystem>();
        private ConfigEntry<KeyCode> shopKey;
        private ConfigEntry<string> nutsBalanceVariable;
        private ManualLogSource log;
        private Transform catalogTemplateRoot;
        private Vector2 scroll;
        private string status = "";
        private float statusUntil;
        private GUIStyle titleStyle;
        private GUIStyle labelStyle;
        private GUIStyle smallStyle;
        private GUIStyle buttonStyle;
        private Texture2D rustTexture;
        private Texture2D horizontalRebar;
        private Texture2D verticalRebar;
        private Texture2D rivetTexture;
        private Texture2D plankTexture;
        private Texture2D plankHoverTexture;
        private Texture2D plankDownTexture;
        private Font uiFont;
        private Camera previewCamera;
        private Light previewLight;
        private GameObject previewCameraObject;
        private GameObject previewLightObject;
        private RenderTexture previewTarget;
        private bool isOpen;
        private bool drawErrorLogged;
        private float previousTimeScale;
        private CursorLockMode previousCursorLock;
        private bool previousCursorVisible;

        internal bool IsOpen
        {
            get { return isOpen; }
        }

        internal void Initialize(
            ConfigEntry<KeyCode> configuredShopKey,
            ConfigEntry<string> configuredNutsVariable,
            ManualLogSource logger)
        {
            shopKey = configuredShopKey;
            nutsBalanceVariable = configuredNutsVariable;
            log = logger;
            LoadGameTheme();
        }

        private void LoadGameTheme()
        {
            string gameThemePath = Path.Combine(Paths.PluginPath, "Apocasetter", "theme", "game");
            rustTexture = LoadThemeTexture(gameThemePath, "rust.jpg");
            horizontalRebar = LoadThemeTexture(gameThemePath, "rebar_h.png");
            verticalRebar = LoadThemeTexture(gameThemePath, "rebar_v.png");
            rivetTexture = LoadThemeTexture(gameThemePath, "rivet.png");
            plankTexture = LoadThemeTexture(gameThemePath, "plank.png");
            if (plankTexture != null)
            {
                plankHoverTexture = TintTexture(plankTexture, 1.25f);
                plankDownTexture = TintTexture(plankTexture, 0.72f);
            }

            try
            {
                uiFont = Font.CreateDynamicFontFromOSFont(
                    new[] { "Microsoft YaHei", "SimHei", "Segoe UI", "Arial" },
                    16);
            }
            catch (Exception exception)
            {
                log.LogWarning("Could not load a CJK shop font: " + exception.Message);
            }

            if (rustTexture == null || plankTexture == null)
                log.LogWarning("Apocasetter game theme assets were not found; QuickSale will use fallback styling.");
        }

        private Texture2D LoadThemeTexture(string directory, string fileName)
        {
            string path = Path.Combine(directory, fileName);
            if (!File.Exists(path))
                return null;

            try
            {
                Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(texture, File.ReadAllBytes(path), false))
                {
                    Destroy(texture);
                    return null;
                }

                texture.hideFlags = HideFlags.HideAndDontSave;
                texture.wrapMode = TextureWrapMode.Repeat;
                return texture;
            }
            catch (Exception exception)
            {
                log.LogWarning("Could not load Apocasetter texture " + path + ": " + exception.Message);
                return null;
            }
        }

        private static Texture2D TintTexture(Texture2D source, float multiplier)
        {
            Texture2D result = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = source.wrapMode,
                filterMode = source.filterMode
            };
            Color[] pixels = source.GetPixels();
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i].r = Mathf.Clamp01(pixels[i].r * multiplier);
                pixels[i].g = Mathf.Clamp01(pixels[i].g * multiplier);
                pixels[i].b = Mathf.Clamp01(pixels[i].b * multiplier);
            }

            result.SetPixels(pixels);
            result.Apply();
            return result;
        }

        private void DestroyThemeTextures()
        {
            Texture2D[] textures =
            {
                rustTexture, horizontalRebar, verticalRebar, rivetTexture,
                plankTexture, plankHoverTexture, plankDownTexture
            };
            foreach (Texture2D texture in textures)
            {
                if (texture != null)
                    Destroy(texture);
            }
        }

        private void Update()
        {
            if (isOpen)
            {
                if (Input.GetKeyDown(shopKey.Value) || Input.GetKeyDown(KeyCode.Escape))
                    Close();

                return;
            }

            if (Input.GetKeyDown(shopKey.Value))
                Open();
        }

        private void OnDestroy()
        {
            if (isOpen)
            {
                isOpen = false;
                RestoreAfterClose();
            }

            DestroyThemeTextures();
            if (catalogTemplateRoot != null)
                Destroy(catalogTemplateRoot.gameObject);
        }

        private void Open()
        {
            isOpen = true;
            previousTimeScale = Time.timeScale;
            previousCursorLock = Cursor.lockState;
            previousCursorVisible = Cursor.visible;
            Time.timeScale = 0f;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            status = "";
            scroll = Vector2.zero;
            RefreshCatalog();

            mutedEventSystems.Clear();
            foreach (EventSystem eventSystem in FindObjectsOfType<EventSystem>())
            {
                if (eventSystem != null && eventSystem.enabled)
                {
                    eventSystem.enabled = false;
                    mutedEventSystems.Add(eventSystem);
                }
            }
        }

        private void Close()
        {
            isOpen = false;
            RestoreAfterClose();
            ReleaseModelPreviews();
        }

        private void RestoreAfterClose()
        {
            Time.timeScale = previousTimeScale;
            Cursor.lockState = previousCursorLock;
            Cursor.visible = previousCursorVisible;

            foreach (EventSystem eventSystem in mutedEventSystems)
            {
                if (eventSystem != null)
                    eventSystem.enabled = true;
            }

            mutedEventSystems.Clear();
        }

        private void RefreshCatalog()
        {
            products.Clear();
            CatalogBuild build = new CatalogBuild();
            try
            {
                EnsureCatalogTemplateRoot();
                ClearCatalogTemplates();

                List<GameObject> candidates = QuickSaleApi.GetAmmoItemCandidates();
                foreach (GameObject candidate in candidates)
                {
                    if (candidate == null || !QuickSaleApi.IsAmmoProduct(candidate))
                        continue;

                    if (candidate.scene.IsValid())
                        TryAddSceneCatalogCandidate(candidate, build);
                    else
                        TryAddCatalogCandidate(candidate, candidate, false, build);
                }

                foreach (StoreProduct product in build.Products.Values)
                {
                    if (!product.HasBasePrice)
                        continue;

                    double stackPrice = Math.Ceiling(
                        (double)product.BaseUnitPrice * product.StackSize * StorePriceMultiplier);
                    if (stackPrice > int.MaxValue)
                    {
                        build.RecordCandidateFailure(
                            product.Prefab,
                            "The full-stack price exceeds the supported Nuts balance.");
                        continue;
                    }

                    product.UnitPrice = Mathf.Max(1, (int)stackPrice);
                    product.HasPrice = true;
                    if (product.StackSize > 1 && build.StackPriceSamples.Count < 20)
                    {
                        build.StackPriceSamples.Add(
                            product.Name + " x" + product.StackSize + " = " + product.UnitPrice + " Nuts");
                    }
                }

                products.AddRange(build.Products.Values.Where(product => product.Prefab != null));
                products.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
                DestroyUnusedCatalogTemplates();

                int unpricedProductCount = products.Count(product => !product.HasPrice);
                log.LogInfo(
                    "Ammo shop catalog: " + products.Count + " products (" +
                    (products.Count - unpricedProductCount) + " priced, " + unpricedProductCount +
                    " unpriced) from " + build.CandidateCount +
                    " loaded candidates; " +
                    build.SkippedWithoutPrice + " had no native BuyValue or readable Value FSM price; " +
                    build.DuplicateProducts + " duplicates removed.");
                if (build.UnpricedSample.Count > 0)
                    log.LogInfo("Ammo items without a price (sample): " + string.Join(" | ", build.UnpricedSample.ToArray()));
                if (build.StackPriceSamples.Count > 0)
                    log.LogInfo("Stack prices (sample): " + string.Join(" | ", build.StackPriceSamples.ToArray()));
                if (build.CandidateFailures > 0)
                {
                    log.LogError(
                        "Ammo catalog had " + build.CandidateFailures +
                        " item candidates fail. Samples: " +
                        string.Join(" | ", build.FailureSamples.ToArray()));
                    SetStatus("弹药目录有 " + build.CandidateFailures + " 个物品读取失败。");
                }
                else
                {
                    SetStatus(
                        "弹药目录就绪，共找到 " + products.Count + " 件商品；" +
                        (products.Count - unpricedProductCount) + " 件可购买，" +
                        unpricedProductCount + " 件暂无价格。");
                }

                log.LogInfo(
                    "QuickSale ammo shop opened with " + products.Count + " products, " +
                    (products.Count - unpricedProductCount) + " priced.");
            }
            catch (Exception exception)
            {
                log.LogError("Ammo catalog refresh failed: " + exception);
                SetStatus("弹药目录加载失败，请查看插件日志。");
            }
        }

        private void TryAddSceneCatalogCandidate(GameObject candidate, CatalogBuild build)
        {
            if (candidate == null)
                return;

            try
            {
                string productKey = QuickSaleApi.GetShopItemKey(candidate);
                StoreProduct existingProduct;
                if (build.Products.TryGetValue(productKey, out existingProduct) &&
                    existingProduct.Prefab != null)
                {
                    TryAddCatalogCandidate(
                        candidate,
                        existingProduct.Prefab,
                        existingProduct.IsSceneTemplate,
                        build);
                    return;
                }

                GameObject template = QuickSaleApi.CreateSceneItemTemplate(candidate, catalogTemplateRoot);
                if (template == null)
                {
                    build.RecordCandidateFailure(candidate, "Could not preserve the scene object as a shop template.");
                    return;
                }

                TryAddCatalogCandidate(candidate, template, true, build);
            }
            catch (Exception exception)
            {
                build.RecordCandidateFailure(candidate, exception);
            }
        }

        private void TryAddCatalogCandidate(
            GameObject source,
            GameObject prefab,
            bool isSceneTemplate,
            CatalogBuild build)
        {
            try
            {
                AddCatalogCandidate(source, prefab, isSceneTemplate, build);
            }
            catch (Exception exception)
            {
                build.RecordCandidateFailure(source, exception);
            }
        }

        private void AddCatalogCandidate(
            GameObject source,
            GameObject prefab,
            bool isSceneTemplate,
            CatalogBuild build)
        {
            build.CandidateCount++;
            string itemName = QuickSaleApi.GetItemLabel(source);
            if (!QuickSaleApi.IsAmmoProduct(source))
                return;

            string productKey = QuickSaleApi.GetShopItemKey(source);
            StoreProduct product;
            if (!build.Products.TryGetValue(productKey, out product))
            {
                product = new StoreProduct
                {
                    Prefab = prefab,
                    IsSceneTemplate = isSceneTemplate,
                    Name = itemName,
                    StackSize = QuickSaleApi.GetItemStackQuantity(source),
                };
                build.Products.Add(productKey, product);
            }
            else
            {
                build.DuplicateProducts++;
                product.StackSize = Math.Max(
                    product.StackSize,
                    QuickSaleApi.GetItemStackQuantity(source));
                if (product.IsSceneTemplate && !isSceneTemplate)
                {
                    if (product.Prefab != null)
                        Destroy(product.Prefab);

                    product.Prefab = prefab;
                    product.IsSceneTemplate = false;
                    product.Name = itemName;
                }
            }

            int basePrice;
            if (!QuickSaleApi.TryGetShopBasePrice(source, out basePrice))
            {
                build.SkippedWithoutPrice++;
                if (build.UnpricedSample.Count < 20)
                    build.UnpricedSample.Add("[" + (QuickSaleApi.GetItemId(source) ?? "?") + "] " + itemName);
                return;
            }

            if (!product.HasBasePrice)
            {
                product.BaseUnitPrice = basePrice;
                product.HasBasePrice = true;
            }
        }

        private void EnsureCatalogTemplateRoot()
        {
            if (catalogTemplateRoot != null)
                return;

            GameObject root = new GameObject("QuickSale.CatalogTemplates");
            root.hideFlags = HideFlags.HideInHierarchy;
            root.transform.SetParent(transform, false);
            root.SetActive(false);
            catalogTemplateRoot = root.transform;
        }

        private void ClearCatalogTemplates()
        {
            if (catalogTemplateRoot == null)
                return;

            for (int i = catalogTemplateRoot.childCount - 1; i >= 0; i--)
                Destroy(catalogTemplateRoot.GetChild(i).gameObject);
        }

        private void DestroyUnusedCatalogTemplates()
        {
            if (catalogTemplateRoot == null)
                return;

            HashSet<int> retainedTemplates = new HashSet<int>(
                products
                    .Where(product => product.IsSceneTemplate && product.Prefab != null)
                    .Select(product => product.Prefab.GetInstanceID()));
            for (int i = catalogTemplateRoot.childCount - 1; i >= 0; i--)
            {
                GameObject template = catalogTemplateRoot.GetChild(i).gameObject;
                if (!retainedTemplates.Contains(template.GetInstanceID()))
                    Destroy(template);
            }
        }

        private void Purchase(StoreProduct product, int quantity)
        {
            if (!product.HasPrice)
            {
                SetStatus("该弹药暂无可用价格，暂不可购买。");
                return;
            }

            FsmInt balance = QuickSaleApi.FindNutsBalance(nutsBalanceVariable.Value);
            if (balance == null)
            {
                SetStatus("未找到 Nuts 余额变量，请检查插件配置。");
                return;
            }

            long totalCost = (long)product.UnitPrice * quantity;
            if (totalCost > int.MaxValue || balance.Value < totalCost)
            {
                SetStatus("Nuts 不足，需要 " + totalCost + "，当前余额 " + balance.Value + "。");
                return;
            }

            GameObject playerCamera = GameObject.Find("PlayerCamera");
            if (playerCamera == null)
            {
                SetStatus("无法找到玩家位置，购买失败。");
                return;
            }

            bool isAmmoStack = string.Equals(
                QuickSaleApi.GetItemId(product.Prefab),
                "ammo",
                StringComparison.OrdinalIgnoreCase);
            long totalUnitsLong = (long)product.StackSize * quantity;
            if (totalUnitsLong > int.MaxValue)
            {
                SetStatus("购买数量过大，无法生成。");
                return;
            }

            int totalUnits = (int)totalUnitsLong;
            int unitsToDrop = isAmmoStack ? totalUnits : quantity;
            int unitsPerDrop = isAmmoStack ? Math.Max(1, product.StackSize) : 1;
            int unitsToAdd = 0;
            FsmInt reserve = null;
            string reserveLookupError = null;
            if (isAmmoStack)
            {
                FsmInt capacity;
                if (QuickSaleApi.TryGetAmmoReserve(product.Prefab, out reserve, out capacity, out reserveLookupError))
                {
                    long availableCapacity = Math.Max(0L, (long)capacity.Value - reserve.Value);
                    unitsToAdd = (int)Math.Min(availableCapacity, totalUnits);
                    unitsToDrop = totalUnits - unitsToAdd;
                }
                else
                {
                    log.LogWarning(
                        "Could not resolve the player's reserve-ammo counter for " +
                        product.Name + "; purchased ammo will be dropped as an item. " + reserveLookupError);
                }
            }

            List<GameObject> purchasedItems;
            try
            {
                purchasedItems = CreatePurchasedDrops(
                    product,
                    unitsToDrop,
                    unitsPerDrop,
                    isAmmoStack,
                    playerCamera);
            }
            catch (Exception exception)
            {
                log.LogError("Failed to create purchased items; Nuts were not deducted: " + exception);
                SetStatus("商品生成失败，未扣除 Nuts。");
                return;
            }

            if (unitsToAdd > 0)
                reserve.Value += unitsToAdd;
            balance.Value -= (int)totalCost;
            foreach (GameObject purchasedItem in purchasedItems)
                QuickSaleApi.ApplyDropPhysics(purchasedItem, playerCamera.transform.forward);

            string result;
            if (isAmmoStack && reserve != null)
            {
                result = "备用弹药 +" + unitsToAdd;
                if (unitsToDrop > 0)
                    result += "，地面掉落 " + unitsToDrop;
            }
            else if (isAmmoStack)
            {
                result = "备用弹药变量未匹配，弹药箱已掉落在地面";
            }
            else
            {
                result = "物品已掉落在地面";
            }

            SetStatus(
                "已购买 " + product.Name + " x" + quantity + "，" + result +
                "，花费 " + totalCost + " Nuts。");
        }

        private List<GameObject> CreatePurchasedDrops(
            StoreProduct product,
            int unitsToDrop,
            int unitsPerDrop,
            bool isAmmoStack,
            GameObject playerCamera)
        {
            List<GameObject> purchasedItems = new List<GameObject>();
            if (unitsToDrop <= 0)
                return purchasedItems;

            Transform cameraTransform = playerCamera.transform;
            Vector3 spawnOrigin = cameraTransform.position +
                                  cameraTransform.forward * 1.25f -
                                  cameraTransform.up * 0.5f;
            int remaining = unitsToDrop;
            try
            {
                while (remaining > 0)
                {
                    int dropUnits = Math.Min(unitsPerDrop, remaining);
                    int index = purchasedItems.Count;
                    int column = index % 5;
                    int row = index / 5;
                    Vector3 offset = cameraTransform.right * ((column - 2) * 0.18f) +
                                     cameraTransform.forward * (row * 0.18f);
                    GameObject purchasedItem = Instantiate(
                        product.Prefab,
                        spawnOrigin + offset,
                        Quaternion.identity);
                    purchasedItems.Add(purchasedItem);

                    int stackQuantity = isAmmoStack ? dropUnits : product.StackSize;
                    if ((isAmmoStack || stackQuantity > 1) &&
                        !QuickSaleApi.SetItemStackQuantity(purchasedItem, stackQuantity))
                    {
                        throw new InvalidOperationException(
                            "The product's stack quantity could not be set to " + stackQuantity + ".");
                    }

                    purchasedItem.SetActive(true);
                    remaining -= dropUnits;
                }
            }
            catch
            {
                foreach (GameObject purchasedItem in purchasedItems)
                {
                    if (purchasedItem != null)
                        Destroy(purchasedItem);
                }

                throw;
            }

            return purchasedItems;
        }

        private void SetStatus(string message)
        {
            status = message;
            statusUntil = Time.unscaledTime + 4f;
        }

        private void OnGUI()
        {
            if (!isOpen)
                return;

            GUI.depth = -1000;
            Event currentEvent = Event.current;
            float scale = Mathf.Clamp(Mathf.Min(Screen.width / 1080f, Screen.height / 700f), 0.55f, 1.2f);
            const float windowWidth = 1000f;
            const float windowHeight = 650f;
            Matrix4x4 previousMatrix = GUI.matrix;
            Color previousColor = GUI.color;
            GUI.matrix = Matrix4x4.TRS(
                new Vector3((Screen.width - windowWidth * scale) * 0.5f, (Screen.height - windowHeight * scale) * 0.5f, 0f),
                Quaternion.identity,
                Vector3.one * scale);

            try
            {
                DrawWindow(windowWidth, windowHeight);
            }
            catch (Exception exception)
            {
                if (!drawErrorLogged)
                {
                    drawErrorLogged = true;
                    log.LogError("QuickSale shop drawing failed: " + exception);
                }
            }
            finally
            {
                GUI.matrix = previousMatrix;
                GUI.color = previousColor;
                GUI.enabled = true;
            }

            if (currentEvent.type != EventType.Used &&
                (currentEvent.isMouse || currentEvent.isKey || currentEvent.type == EventType.ScrollWheel))
                currentEvent.Use();
        }

        private void DrawWindow(float width, float height)
        {
            EnsureStyles();
            float scale = GUI.matrix.m00;
            Vector3 offset = GUI.matrix.GetColumn(3);
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            GUI.DrawTexture(
                new Rect(-offset.x / scale, -offset.y / scale, Screen.width / scale, Screen.height / scale),
                Texture2D.whiteTexture);
            GUI.color = Color.white;
            DrawGameFrame(width, height);
            GUI.color = Color.white;

            DrawOutlinedLabel(new Rect(30f, 20f, 620f, 46f), "弹药商店", titleStyle, new Color(0.95f, 0.86f, 0.12f, 1f));
            FsmInt balance = QuickSaleApi.FindNutsBalance(nutsBalanceVariable.Value);
            string balanceText = balance == null ? "坚果：不可用" : "坚果： " + balance.Value;
            DrawOutlinedLabel(new Rect(670f, 24f, 230f, 32f), balanceText, labelStyle, Color.white);
            if (DrawPlankButton(new Rect(width - 65f, 18f, 40f, 38f), "X", buttonStyle))
                Close();

            Rect scrollArea = new Rect(28f, 82f, width - 56f, height - 140f);
            const float rowHeight = 92f;
            float contentHeight = Mathf.Max(scrollArea.height, products.Count * rowHeight);
            scroll = GUI.BeginScrollView(
                scrollArea,
                scroll,
                new Rect(0f, 0f, scrollArea.width - 18f, contentHeight));

            GUI.enabled = balance != null;
            int firstVisible = Mathf.Max(0, Mathf.FloorToInt(scroll.y / rowHeight) - 1);
            int lastVisible = Mathf.Min(
                products.Count,
                Mathf.CeilToInt((scroll.y + scrollArea.height) / rowHeight) + 1);
            for (int i = firstVisible; i < lastVisible; i++)
                DrawProduct(products[i], i, rowHeight, scrollArea.width - 18f);
            GUI.enabled = true;
            GUI.EndScrollView();

            if (products.Count == 0)
                DrawOutlinedLabel(new Rect(42f, 180f, width - 84f, 34f), "当前没有可购买的弹药。", labelStyle, Color.white);

            if (!string.IsNullOrEmpty(status) && Time.unscaledTime < statusUntil)
                DrawOutlinedLabel(new Rect(30f, height - 46f, width - 60f, 26f), status, smallStyle, Color.white);
            else
                DrawOutlinedLabel(new Rect(30f, height - 46f, width - 60f, 26f), "商人标价 +20% · 满仓后弹药掉落地面 · 按 " + shopKey.Value + " / Esc 关闭", smallStyle, new Color(0.82f, 0.78f, 0.70f, 1f));
        }

        private void DrawGameFrame(float width, float height)
        {
            if (rustTexture != null)
                GUI.DrawTexture(new Rect(0f, 0f, width, height), rustTexture, ScaleMode.StretchToFill);
            else
            {
                GUI.color = new Color(0.19f, 0.16f, 0.13f, 1f);
                GUI.DrawTexture(new Rect(0f, 0f, width, height), Texture2D.whiteTexture);
            }

            if (horizontalRebar != null)
            {
                float textureWidth = Mathf.Max(1f, horizontalRebar.width);
                GUI.DrawTextureWithTexCoords(new Rect(0f, 0f, width, 12f), horizontalRebar, new Rect(0f, 0f, width / textureWidth, 1f));
                GUI.DrawTextureWithTexCoords(new Rect(0f, height - 12f, width, 12f), horizontalRebar, new Rect(0f, 0f, width / textureWidth, 1f));
            }

            if (verticalRebar != null)
            {
                float textureHeight = Mathf.Max(1f, verticalRebar.height);
                GUI.DrawTextureWithTexCoords(new Rect(0f, 0f, 12f, height), verticalRebar, new Rect(0f, 0f, 1f, height / textureHeight));
                GUI.DrawTextureWithTexCoords(new Rect(width - 12f, 0f, 12f, height), verticalRebar, new Rect(0f, 0f, 1f, height / textureHeight));
            }

            if (rivetTexture != null)
            {
                GUI.DrawTexture(new Rect(12f, 12f, 22f, 22f), rivetTexture, ScaleMode.ScaleToFit);
                GUI.DrawTexture(new Rect(width - 34f, 12f, 22f, 22f), rivetTexture, ScaleMode.ScaleToFit);
                GUI.DrawTexture(new Rect(12f, height - 34f, 22f, 22f), rivetTexture, ScaleMode.ScaleToFit);
                GUI.DrawTexture(new Rect(width - 34f, height - 34f, 22f, 22f), rivetTexture, ScaleMode.ScaleToFit);
            }
        }

        private static void DrawOutlinedLabel(Rect rect, string text, GUIStyle style, Color color)
        {
            Color previous = GUI.contentColor;
            GUI.contentColor = Color.black;
            GUI.Label(new Rect(rect.x - 1f, rect.y, rect.width, rect.height), text, style);
            GUI.Label(new Rect(rect.x + 1f, rect.y, rect.width, rect.height), text, style);
            GUI.Label(new Rect(rect.x, rect.y - 1f, rect.width, rect.height), text, style);
            GUI.Label(new Rect(rect.x, rect.y + 1f, rect.width, rect.height), text, style);
            GUI.contentColor = color;
            GUI.Label(rect, text, style);
            GUI.contentColor = previous;
        }

        private bool DrawPlankButton(Rect rect, string text, GUIStyle style)
        {
            GUI.color = new Color(1f, 1f, 1f, 0.88f);
            bool clicked = GUI.Button(rect, text, style);
            GUI.color = Color.white;
            return clicked;
        }

        private void DrawProduct(StoreProduct product, int index, float rowHeight, float rowWidth)
        {
            float y = index * rowHeight + 2f;
            GUI.color = new Color(0.06f, 0.045f, 0.035f, 0.8f);
            GUI.DrawTexture(new Rect(6f, y + 2f, rowWidth - 12f, rowHeight - 5f), Texture2D.whiteTexture);
            GUI.color = Color.white;

            Rect previewRect = new Rect(16f, y + 7f, 76f, 76f);
            GUI.color = new Color(0.02f, 0.02f, 0.02f, 0.85f);
            GUI.DrawTexture(previewRect, Texture2D.whiteTexture);
            GUI.color = Color.white;
            if (product.Preview == null && !product.PreviewFailed && Event.current.type == EventType.Repaint)
                product.Preview = CreateModelPreview(product);
            if (product.Preview != null)
                GUI.DrawTexture(new Rect(previewRect.x + 2f, previewRect.y + 2f, previewRect.width - 4f, previewRect.height - 4f), product.Preview, ScaleMode.ScaleToFit);
            else
                GUI.Label(previewRect, "3D", smallStyle);

            DrawOutlinedLabel(new Rect(108f, y + 15f, 390f, 30f), product.Name, labelStyle, Color.white);
            DrawOutlinedLabel(
                new Rect(108f, y + 48f, 350f, 22f),
                product.HasPrice
                    ? "每组 x" + product.StackSize + " · " + product.UnitPrice + " Nuts"
                    : "每组 x" + product.StackSize + " · 暂无价格，暂不可购买",
                smallStyle,
                product.HasPrice
                    ? new Color(0.85f, 0.82f, 0.74f, 1f)
                    : new Color(1f, 0.65f, 0.45f, 1f));

            int[] quantities = { 1, 10, 100 };
            bool previousEnabled = GUI.enabled;
            GUI.enabled = previousEnabled && product.HasPrice;
            for (int i = 0; i < quantities.Length; i++)
            {
                int quantity = quantities[i];
                long cost = (long)product.UnitPrice * quantity;
                Rect buttonRect = new Rect(rowWidth - 294f + i * 96f, y + 13f, 86f, 48f);
                string buttonLabel = product.HasPrice
                    ? "x" + quantity + "\n" + cost
                    : "x" + quantity + "\n无价";
                if (DrawPlankButton(buttonRect, buttonLabel, buttonStyle))
                    Purchase(product, quantity);
            }
            GUI.enabled = previousEnabled;
        }

        private Texture2D CreateModelPreview(StoreProduct product)
        {
            GameObject previewRoot = null;
            RenderTexture previousTarget = RenderTexture.active;
            try
            {
                EnsurePreviewCamera();
                previewRoot = new GameObject("QuickSale.PreviewModel");
                previewRoot.hideFlags = HideFlags.HideAndDontSave;
                previewRoot.SetActive(false);
                GameObject model = Instantiate(product.Prefab, previewRoot.transform);
                model.transform.localPosition = Vector3.zero;
                model.transform.localRotation = Quaternion.Euler(0f, 35f, 0f);
                SetLayerRecursively(model.transform, PreviewLayer);

                MonoBehaviour[] scripts = model.GetComponentsInChildren<MonoBehaviour>(true);
                foreach (MonoBehaviour script in scripts)
                    DestroyImmediate(script);
                Collider[] colliders = model.GetComponentsInChildren<Collider>(true);
                foreach (Collider collider in colliders)
                    DestroyImmediate(collider);
                Rigidbody[] rigidbodies = model.GetComponentsInChildren<Rigidbody>(true);
                foreach (Rigidbody body in rigidbodies)
                    DestroyImmediate(body);
                Behaviour[] behaviours = model.GetComponentsInChildren<Behaviour>(true);
                foreach (Behaviour behaviour in behaviours)
                    behaviour.enabled = false;

                previewRoot.SetActive(true);
                Renderer[] renderers = model.GetComponentsInChildren<Renderer>(true)
                    .Where(renderer => renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy)
                    .ToArray();
                if (renderers.Length == 0)
                {
                    product.PreviewFailed = true;
                    return null;
                }

                Bounds bounds = renderers[0].bounds;
                for (int i = 1; i < renderers.Length; i++)
                    bounds.Encapsulate(renderers[i].bounds);

                float radius = Mathf.Max(bounds.extents.magnitude, 0.1f);
                Vector3 viewDirection = (Quaternion.Euler(20f, 35f, 0f) * Vector3.forward).normalized;
                previewCamera.transform.position = bounds.center - viewDirection * radius * 3f;
                previewCamera.transform.rotation = Quaternion.LookRotation(viewDirection, Vector3.up);
                previewCamera.orthographicSize = Mathf.Max(bounds.extents.y, bounds.extents.x, bounds.extents.z) * 1.35f;
                previewCamera.farClipPlane = radius * 8f + 2f;
                previewLight.transform.rotation = Quaternion.Euler(35f, -25f, 0f);
                previewLight.transform.position = bounds.center - viewDirection * radius;
                previewCamera.Render();

                RenderTexture.active = previewTarget;
                Texture2D preview = new Texture2D(128, 128, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Bilinear
                };
                preview.ReadPixels(new Rect(0f, 0f, 128f, 128f), 0, 0);
                preview.Apply();
                return preview;
            }
            catch (Exception exception)
            {
                product.PreviewFailed = true;
                log.LogWarning("Could not render a 3D preview for " + product.Name + ": " + exception.Message);
                return null;
            }
            finally
            {
                RenderTexture.active = previousTarget;
                if (previewRoot != null)
                    DestroyImmediate(previewRoot);
            }
        }

        private void EnsurePreviewCamera()
        {
            if (previewCamera != null && previewTarget != null)
                return;

            if (previewCamera == null)
            {
                previewCameraObject = new GameObject("QuickSale.PreviewCamera");
                previewCameraObject.hideFlags = HideFlags.HideAndDontSave;
                previewCamera = previewCameraObject.AddComponent<Camera>();
                previewCamera.enabled = false;
                previewCamera.clearFlags = CameraClearFlags.SolidColor;
                previewCamera.backgroundColor = new Color(0f, 0f, 0f, 0f);
                previewCamera.cullingMask = 1 << PreviewLayer;
                previewCamera.orthographic = true;
                previewCamera.nearClipPlane = 0.01f;
                previewCamera.aspect = 1f;

                previewLightObject = new GameObject("QuickSale.PreviewLight");
                previewLightObject.hideFlags = HideFlags.HideAndDontSave;
                previewLight = previewLightObject.AddComponent<Light>();
                previewLight.type = LightType.Directional;
                previewLight.intensity = 1.25f;
                previewLight.cullingMask = 1 << PreviewLayer;
            }

            previewTarget = new RenderTexture(128, 128, 16, RenderTextureFormat.ARGB32)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear
            };
            previewTarget.Create();
            previewCamera.targetTexture = previewTarget;
        }

        private static void SetLayerRecursively(Transform root, int layer)
        {
            root.gameObject.layer = layer;
            foreach (Transform child in root)
                SetLayerRecursively(child, layer);
        }

        private void ReleaseModelPreviews()
        {
            foreach (StoreProduct product in products)
            {
                if (product.Preview != null)
                    Destroy(product.Preview);
                product.Preview = null;
                product.PreviewFailed = false;
            }

            if (previewCameraObject != null)
                Destroy(previewCameraObject);
            if (previewLightObject != null)
                Destroy(previewLightObject);
            if (previewTarget != null)
            {
                previewTarget.Release();
                Destroy(previewTarget);
            }

            previewCamera = null;
            previewLight = null;
            previewCameraObject = null;
            previewLightObject = null;
            previewTarget = null;
        }

        private void EnsureStyles()
        {
            if (titleStyle != null)
                return;

            titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 30,
                fontStyle = FontStyle.Bold,
                normal = { textColor = new Color(0.91f, 0.78f, 0.55f, 1f) }
            };
            labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 18,
                normal = { textColor = new Color(0.91f, 0.86f, 0.73f, 1f) }
            };
            smallStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                normal = { textColor = new Color(0.72f, 0.66f, 0.55f, 1f) }
            };
            buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                wordWrap = true,
                normal = { textColor = new Color(0.95f, 0.86f, 0.67f, 1f) }
            };
            if (uiFont != null)
            {
                titleStyle.font = uiFont;
                labelStyle.font = uiFont;
                smallStyle.font = uiFont;
                buttonStyle.font = uiFont;
            }

            if (plankTexture != null)
            {
                buttonStyle.border = new RectOffset(16, 16, 12, 12);
                buttonStyle.normal.background = plankTexture;
                buttonStyle.hover.background = plankHoverTexture;
                buttonStyle.active.background = plankDownTexture;
                buttonStyle.onNormal.background = plankTexture;
            }
        }

        private sealed class StoreProduct
        {
            internal GameObject Prefab;
            internal bool IsSceneTemplate;
            internal string Name;
            internal int StackSize = 1;
            internal int BaseUnitPrice;
            internal int UnitPrice;
            internal bool HasBasePrice;
            internal bool HasPrice;
            internal Texture2D Preview;
            internal bool PreviewFailed;
        }

        private sealed class CatalogBuild
        {
            internal readonly Dictionary<string, StoreProduct> Products =
                new Dictionary<string, StoreProduct>(StringComparer.OrdinalIgnoreCase);
            internal readonly List<string> UnpricedSample = new List<string>();
            internal readonly List<string> StackPriceSamples = new List<string>();
            internal readonly List<string> FailureSamples = new List<string>();
            internal int CandidateCount;
            internal int SkippedWithoutPrice;
            internal int DuplicateProducts;
            internal int CandidateFailures;

            internal void RecordCandidateFailure(GameObject item, object error)
            {
                CandidateFailures++;
                string itemName = item == null ? "<null>" : item.name;
                AddFailureSample(itemName + ": " + error);
            }

            private void AddFailureSample(string message)
            {
                if (FailureSamples.Count < 10)
                    FailureSamples.Add(message);
            }
        }
    }
}
