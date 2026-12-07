using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace VOERealTimeOutpost
{
    public class Dialog_SwitchProduction : Window
    {
        private const float RowHeight  = 120f;
        private const float IconSize   = 80f;
        private const float ButtonW    = 120f;
        private const float ButtonH    = 36f;
        private const float Padding    = 12f;
        private const float ScrollBarW = 16f;

        private readonly Outpost_SubColony outpost;
        private Vector2 scrollPos;

        private static readonly List<SubColonyMode> AvailableModes = new List<SubColonyMode>
        {
            SubColonyMode.Scavenging,
            //used to be called farming, but it produces packaged surviavl meals only now
            SubColonyMode.FoodProcessingPlant,
            SubColonyMode.Mine,
            SubColonyMode.Town
        };

        public Dialog_SwitchProduction(Outpost_SubColony outpost)
        {
            this.outpost          = outpost;
            doCloseX              = true;
            doCloseButton         = false;
            closeOnClickedOutside = true;
            absorbInputAroundWindow = false;
            forcePause            = true;
        }

        public override Vector2 InitialSize =>
            new Vector2(520f, Mathf.Min(100f + AvailableModes.Count * RowHeight + 40f, UI.screenHeight - 100f));

        public override void DoWindowContents(Rect inRect)
        {
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 35f), "Switch Production Mode");
            Text.Font = GameFont.Small;

            GUI.color = Color.gray;
            Widgets.Label(new Rect(0f, 35f, inRect.width, 20f),
                $"Currently: {outpost.CurrentMode.Label()}   |   Switching takes 1 real-time hour.");
            GUI.color = Color.white;

            float listY     = 60f;
            Rect  outerRect = new Rect(0f, listY, inRect.width, inRect.height - listY);
            Rect  viewRect  = new Rect(0f, 0f, outerRect.width - ScrollBarW,
                                       AvailableModes.Count * RowHeight);

            Widgets.BeginScrollView(outerRect, ref scrollPos, viewRect);
            for (int i = 0; i < AvailableModes.Count; i++)
                DrawModeRow(new Rect(0f, i * RowHeight, viewRect.width, RowHeight),
                            AvailableModes[i], i);
            Widgets.EndScrollView();
        }

        private void DrawModeRow(Rect rect, SubColonyMode mode, int index)
        {
            if (index % 2 == 0) Widgets.DrawAltRect(rect);

            bool isCurrent = mode == outpost.CurrentMode;

            // Icon
            Rect iconRect = new Rect(Padding, rect.y + (RowHeight - IconSize) / 2f, IconSize, IconSize);
            Texture2D icon = SubColonyTextures.GetModeIcon(mode);
            if (icon != null)
                GUI.DrawTexture(iconRect, icon, ScaleMode.ScaleToFit);
            else
            {
                GUI.color = Color.gray;
                Widgets.DrawBox(iconRect);
                GUI.color = Color.white;
            }

            // Text
            float textX = iconRect.xMax + Padding;
            float textW = rect.width - textX - ButtonW - Padding * 2f;

            Text.Font = GameFont.Small;
            GUI.color = isCurrent ? Color.green : Color.white;
            Widgets.Label(new Rect(textX, rect.y + Padding, textW, 22f),
                mode.Label() + (isCurrent ? "  (current)" : ""));
            GUI.color = Color.white;

            Text.Font = GameFont.Tiny;
            GUI.color = Color.gray;
            Widgets.Label(new Rect(textX, rect.y + Padding + 24f, textW, RowHeight - Padding * 2f - 24f),
                mode.Description());
            GUI.color = Color.white;
            Text.Font = GameFont.Small;

            // Button
            Rect btnRect = new Rect(rect.xMax - ButtonW - Padding,
                                    rect.y + (RowHeight - ButtonH) / 2f,
                                    ButtonW, ButtonH);

            if (isCurrent)
            {
                GUI.color = Color.gray;
                Widgets.ButtonText(btnRect, "Current");
                GUI.color = Color.white;
            }
            else if (Widgets.ButtonText(btnRect, "Switch"))
            {
                outpost.StartSwitch(mode);
                Close();
            }
        }
    }

    /// <summary>
    /// Texture cache for mode icons. Add entries here as modes are added.
    /// For the outpost switching menu mind you. not the world map itself
    /// </summary>
    [StaticConstructorOnStartup]
    public static class SubColonyTextures
    {
        private static readonly Texture2D ScavengingIcon = ContentFinder<Texture2D>.Get("WorldObjects/OutpostScavenging", false);
        private static readonly Texture2D FoodIcon       = ContentFinder<Texture2D>.Get("WorldObjects/OutpostFarming", false);
        private static readonly Texture2D MineIcon       = ContentFinder<Texture2D>.Get("WorldObjects/OutpostMining", false);
        private static readonly Texture2D TownIcon       = ContentFinder<Texture2D>.Get("WorldObjects/OutpostTown", false);

        public static Texture2D GetModeIcon(SubColonyMode mode)
        {
            switch (mode)
            {
                case SubColonyMode.Scavenging:          return ScavengingIcon;
                case SubColonyMode.FoodProcessingPlant: return FoodIcon;   // uses the farming icon
                case SubColonyMode.Mine:                return MineIcon;
                case SubColonyMode.Town:                return TownIcon;
                default:                                return null;
            }
        }
    }
}