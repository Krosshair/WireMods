using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace WiresSmoothUI
{
    // Valheim greys an icon you can't craft or sell with a colour of no alpha, which its icon
    // shader reads as "grey". No fade can touch that: the icon stays solid while its row or panel
    // fades. These icons get a grey copy of their material instead (measured against Valheim's).
    internal static class GreyIcons
    {
        private static readonly Color Flag = new Color(1f, 0f, 1f, 0f);
        private static readonly Color Shade = new Color(0.485f, 0.485f, 0.485f, 1f);
        private static readonly Dictionary<Material, Material> Greys = new Dictionary<Material, Material>();

        internal static void Apply(Transform list)
        {
            if (list == null || !WiresSmoothUIPlugin.Enabled.Value
                || !(WiresSmoothUIPlugin.PanelAnimations.Value || WiresSmoothUIPlugin.CraftingAnimations.Value))
                return;
            foreach (Image image in list.GetComponentsInChildren<Image>(true))
            {
                if (image.color != Flag || image.material == image.defaultMaterial)
                    continue;
                if (!Greys.TryGetValue(image.material, out Material grey) || grey == null)
                {
                    grey = new Material(image.material);
                    grey.SetFloat("_Saturation", -1f);
                    Greys[image.material] = grey;
                }
                image.material = grey;
                image.color = Shade;
            }
        }
    }

    [HarmonyPatch(typeof(InventoryGui), "UpdateRecipeList")]
    internal static class SmoothUIGreyRecipePatch
    {
        [HarmonyPostfix]
        private static void Postfix(InventoryGui __instance) => GreyIcons.Apply(__instance.m_recipeListRoot);
    }

    [HarmonyPatch(typeof(StoreGui), "FillList")]
    internal static class SmoothUIGreyStorePatch
    {
        [HarmonyPostfix]
        private static void Postfix(StoreGui __instance) => GreyIcons.Apply(__instance.m_listRoot);
    }
}
