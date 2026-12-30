using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace VisualTweaks
{
    public sealed class VisualTweaksMod : Mod
    {
        // Declaration order is the order of the tab strip. Wind is last because it is
        // the only optional tab, so AO being missing never shifts the other tabs.
        private enum SettingsTab
        {
            Gas = 0,
            Ripple = 1,
            Temperature = 2,
            Shield = 3,
            Beam = 4,
            Wind = 5
        }

        private const int TabCount = 6;

        /// <summary>Inner margin of the tab body.</summary>
        private const float PageMargin = 16f;

        /// <summary>Reserved strip at the bottom for the reset button.</summary>
        private const float FooterHeight = 40f;

        private const float ResetButtonWidth = 160f;
        private const float ButtonHeight = 30f;

        /// <summary>Width kept free on the right of the content for the scrollbar.</summary>
        private const float ScrollbarWidth = 16f;

        private const float MinBodyHeight = 60f;

        // Display order of the wind styles. The style constants are not in visual
        // order (Comet = 0, Fine = 1, Particle = 2), so the radio row cannot just
        // index the setting.
        private static readonly int[] StyleOrder =
        {
            VisualTweaksSettings.StyleParticle,
            VisualTweaksSettings.StyleComet,
            VisualTweaksSettings.StyleFine
        };

        private readonly List<TabRecord> tabs = new List<TabRecord>(TabCount);
        private readonly Vector2[] tabScroll = new Vector2[TabCount];
        private readonly float[] tabContentHeight = new float[TabCount];

        // Kept as a field: DoSettingsWindowContents runs every frame while the dialog
        // is open, and a new listing per frame would be pure garbage.
        private readonly Listing_Standard listing = new Listing_Standard();

        private SettingsTab currentTab = SettingsTab.Gas;
        private bool tabsBuilt;
        private bool tabsIncludeWind;

        public VisualTweaksMod(ModContentPack content) : base(content)
        {
            // 创建设置实例并挂到 Mod.settings 上，RimWorld 由此读写设置文件。
            // 设置项本身是 VisualTweaksSettings 的静态字段，这里不需要保存引用。
            GetSettings<VisualTweaksSettings>();
        }

        public override string SettingsCategory()
        {
            return "VisualTweaks_SettingsCategory".Translate();
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            EnsureTabs();

            // AO can be loaded after this window was last opened, and the wind tab
            // does not exist without it.
            if (currentTab == SettingsTab.Wind && !AOIntegration.StreamlineAvailable)
            {
                currentTab = SettingsTab.Gas;
            }

            Rect body = new Rect(inRect);
            //body.yMax -= FooterHeight;
            //DrawFooter(inRect);

            if (tabs.Count == 0)
            {
                return;
            }

            // TabDrawer paints the strip 32 px above the rect it is given, so the
            // section box itself has to start one strip lower.
            float bodyHeight = Mathf.Max(MinBodyHeight, body.height - TabDrawer.TabHeight);
            Rect sectionRect = new Rect(
                body.x,
                body.yMax - bodyHeight,
                body.width,
                bodyHeight);

            Widgets.DrawMenuSection(sectionRect);
            TabDrawer.DrawTabs(sectionRect, tabs);

            DrawTabBody(sectionRect.ContractedBy(PageMargin));
        }

        /// <summary>
        /// Tabs are rebuilt only when the set of visible tabs changes; building them
        /// every frame would allocate a TabRecord and three closures per frame.
        /// </summary>
        private void EnsureTabs()
        {
            bool wind = AOIntegration.StreamlineAvailable;
            if (tabsBuilt && wind == tabsIncludeWind)
            {
                return;
            }

            tabsBuilt = true;
            tabsIncludeWind = wind;
            tabs.Clear();

            tabs.Add(new TabRecord(
                "VisualTweaks_Tab_Gas".Translate(),
                delegate { currentTab = SettingsTab.Gas; },
                () => currentTab == SettingsTab.Gas));

            tabs.Add(new TabRecord(
                "VisualTweaks_Tab_Ripple".Translate(),
                delegate { currentTab = SettingsTab.Ripple; },
                () => currentTab == SettingsTab.Ripple));

            // Heat and cold share one tab: they are two ends of the same dial and each
            // held only a handful of rows, so a separate tab for each cost a slot in the
            // tab strip for very little content. The section headers keep them apart.
            tabs.Add(new TabRecord(
                "VisualTweaks_Tab_Temperature".Translate(),
                delegate { currentTab = SettingsTab.Temperature; },
                () => currentTab == SettingsTab.Temperature));

            // Every shield visual lives on this tab: impact ripple, stock display and
            // the custom dome. They used to sit under the ripple tab only because the
            // ripple shader is involved, which buried most of the shield controls.
            tabs.Add(new TabRecord(
                "VisualTweaks_Tab_Shield".Translate(),
                delegate { currentTab = SettingsTab.Shield; },
                () => currentTab == SettingsTab.Shield));

            // All beam settings live together on one tab: the pulse and sweeping
            // beam replacements plus the heat marks they share. They used to share
            // the shockwave tab with the hit feedback only because both are combat
            // visuals, which buried them under the explosion controls.
            tabs.Add(new TabRecord(
                "VisualTweaks_Tab_Beam".Translate(),
                delegate { currentTab = SettingsTab.Beam; },
                () => currentTab == SettingsTab.Beam));

            // Without AO the streamline layer does not exist at all, so a tab full of
            // controls that configure nothing would be worse than no tab.
            if (wind)
            {
                tabs.Add(new TabRecord(
                    "VisualTweaks_Tab_Wind".Translate(),
                    delegate { currentTab = SettingsTab.Wind; },
                    () => currentTab == SettingsTab.Wind));
            }
        }

        // private void DrawFooter(Rect inRect)
        // {
        //     Rect footer = new Rect(
        //         inRect.x,
        //         inRect.yMax - FooterHeight + 6f,
        //         inRect.width,
        //         FooterHeight - 6f);

        //     // The dialog carries no version anywhere else, and "which build am I on"
        //     // is the first question when a setting looks wrong.
        //     string version = Content?.ModMetaData?.ModVersion ?? string.Empty;
        //     if (!version.NullOrEmpty())
        //     {
        //         TextAnchor anchor = Text.Anchor;
        //         Color color = GUI.color;
        //         Text.Anchor = TextAnchor.MiddleLeft;
        //         GUI.color = new Color(0.6f, 0.6f, 0.6f);
        //         Widgets.Label(footer, "VisualTweaks_Version".Translate(version));
        //         GUI.color = color;
        //         Text.Anchor = anchor;
        //     }

        //     Rect button = new Rect(
        //         footer.xMax - ResetButtonWidth,
        //         footer.y + (footer.height - ButtonHeight) / 2f,
        //         ResetButtonWidth,
        //         ButtonHeight);

        //     if (Widgets.ButtonText(button, "VisualTweaks_Reset".Translate()))
        //     {
        //         VisualTweaksSettings.Reset();
        //     }
        // }

        private void DrawTabBody(Rect outRect)
        {
            int index = (int)currentTab;

            Rect viewRect = new Rect(
                0f,
                0f,
                outRect.width - ScrollbarWidth,
                Mathf.Max(tabContentHeight[index], outRect.height));

            Widgets.BeginScrollView(outRect, ref tabScroll[index], viewRect);

            // Listing.GetRect calls NewColumnIfNeeded, which on overflow would move the
            // rest of the controls into a second column outside viewRect and reset
            // CurHeight, breaking both the layout and the measured scroll height.
            listing.maxOneColumn = true;
            listing.Begin(viewRect);

            switch (currentTab)
            {
                case SettingsTab.Wind:
                    DoWindTab(listing);
                    break;
                case SettingsTab.Gas:
                    DoGasTab(listing);
                    break;
                case SettingsTab.Ripple:
                    DoRippleTab(listing);
                    break;
                case SettingsTab.Temperature:
                    DoTemperatureTab(listing);
                    break;
                case SettingsTab.Shield:
                    DoShieldTab(listing);
                    break;
                case SettingsTab.Beam:
                    DoBeamTab(listing);
                    break;
            }

            listing.End();

            // Measured during Layout so the next frame's viewRect has the right height.
            if (Event.current.type == EventType.Layout)
            {
                tabContentHeight[index] = listing.CurHeight;
            }

            Widgets.EndScrollView();
        }

        /// <summary>
        /// Shown on sections whose effect has no IsoRim 3D version and is therefore
        /// switched off automatically while IsoRim's 3D view is live. Only appears
        /// while the optional IsoRim assembly is loaded; switches to the warning
        /// colour while the effect is actually suppressed right now.
        /// </summary>
        private static void IsoRim3DDisabledNote(
            Listing_Standard listing,
            string idleKey,
            string activeKey)
        {
            if (!IsoRim3DGate.Available)
            {
                return;
            }

            if (IsoRim3DGate.Suppressed)
            {
                SettingsLayout.Warning(listing, activeKey.Translate());
            }
            else
            {
                SettingsLayout.Note(listing, idleKey.Translate());
            }
        }

        private static void DoWindTab(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Wind_GroupRender".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Wind_ReplaceRenderer".Translate(),
                ref VisualTweaksSettings.replaceAORenderer,
                "VisualTweaks_Wind_ReplaceRendererTip".Translate());
            SettingsLayout.Note(listing, "VisualTweaks_Wind_AOButtonHint".Translate());
            IsoRim3DDisabledNote(
                listing,
                "VisualTweaks_IsoRim3D_WindNote",
                "VisualTweaks_IsoRim3D_WindNoteActive");

            SettingsLayout.Header(listing, "VisualTweaks_Wind_GroupStyle".Translate());
            int current = StyleIndexOf(VisualTweaksSettings.style);
            int picked = SettingsLayout.RadioRow(listing, StyleLabels(), current);
            if (picked != current)
            {
                VisualTweaksSettings.style = StyleOrder[picked];
            }

            listing.CheckboxLabeled(
                "VisualTweaks_Wind_ShowGuideLine".Translate(),
                ref VisualTweaksSettings.showGuideLine,
                "VisualTweaks_Wind_ShowGuideLineTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Wind_SmoothField".Translate(),
                ref VisualTweaksSettings.smoothField,
                "VisualTweaks_Wind_SmoothFieldTip".Translate());

            SettingsLayout.Header(listing, "VisualTweaks_Wind_GroupLook".Translate());
            VisualTweaksSettings.density = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Wind_Density".Translate(),
                VisualTweaksSettings.density,
                VisualTweaksSettings.MinDensity,
                VisualTweaksSettings.MaxDensity,
                "VisualTweaks_Wind_DensityTip".Translate());
            VisualTweaksSettings.streakLength = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Wind_StreakLength".Translate(),
                VisualTweaksSettings.streakLength,
                0.5f,
                2f);
            VisualTweaksSettings.speedLengthInfluence = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Wind_SpeedLengthInfluence".Translate(),
                VisualTweaksSettings.speedLengthInfluence,
                0f,
                1f,
                "VisualTweaks_Wind_SpeedLengthInfluenceTip".Translate());
            VisualTweaksSettings.particleLowWindThreshold = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Wind_LowWindThreshold".Translate(),
                VisualTweaksSettings.particleLowWindThreshold,
                0f,
                VisualTweaksSettings.MaxLowWindThreshold,
                "VisualTweaks_Wind_LowWindThresholdTip".Translate());
            VisualTweaksSettings.lineWidth = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Wind_LineWidth".Translate(),
                VisualTweaksSettings.lineWidth,
                0.5f,
                2f);
            VisualTweaksSettings.opacity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Wind_Opacity".Translate(),
                VisualTweaksSettings.opacity,
                VisualTweaksSettings.MinOpacity,
                VisualTweaksSettings.MaxOpacity);
            listing.CheckboxLabeled(
                "VisualTweaks_Wind_ColoredParticles".Translate(),
                ref VisualTweaksSettings.coloredParticles,
                "VisualTweaks_Wind_ColoredParticlesTip".Translate());

            SettingsLayout.Header(listing, "VisualTweaks_Wind_GroupMotion".Translate());
            VisualTweaksSettings.animationSpeed = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Wind_AnimationSpeed".Translate(),
                VisualTweaksSettings.animationSpeed,
                0f,
                2f);
            listing.CheckboxLabeled(
                "VisualTweaks_Wind_SixtyFps".Translate(),
                ref VisualTweaksSettings.sixtyFpsMode,
                "VisualTweaks_Wind_SixtyFpsTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Wind_GpuParticles".Translate(),
                ref VisualTweaksSettings.gpuParticleGeometry,
                "VisualTweaks_Wind_GpuParticlesTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Wind_PauseWhenPaused".Translate(),
                ref VisualTweaksSettings.pauseWhenPaused,
                "VisualTweaks_Wind_PauseWhenPausedTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Wind_ScaleSpeedWithGameSpeed".Translate(),
                ref VisualTweaksSettings.scaleSpeedWithGameSpeed,
                "VisualTweaks_Wind_ScaleSpeedWithGameSpeedTip".Translate());

            SettingsLayout.Finish(listing);
        }

        private static int StyleIndexOf(int style)
        {
            for (int i = 0; i < StyleOrder.Length; i++)
            {
                if (StyleOrder[i] == style)
                {
                    return i;
                }
            }

            return 0;
        }

        private static string[] StyleLabels()
        {
            return new string[]
            {
                "VisualTweaks_Wind_StyleParticle".Translate(),
                "VisualTweaks_Wind_StyleComet".Translate(),
                "VisualTweaks_Wind_StyleFine".Translate()
            };
        }

        // Display order of the shield surface styles. Same reason as StyleOrder
        // above: the radio row is indexed by position, not by the setting value.
        //
        // A belt's Vanilla choice already is the ShieldBubble profile, so it has
        // no separate Bubble row. HexBubble is offered to both families and sits
        // next to Hex because the two share the baked lattice. The dome adds its
        // standalone Bubble as a last, fifth option.
        internal static readonly ShieldDomeStyle[] PersonalShieldStyleOrder =
        {
            ShieldDomeStyle.Vanilla,
            ShieldDomeStyle.Crisp,
            ShieldDomeStyle.Hex,
            ShieldDomeStyle.HexBubble
        };

        internal static readonly ShieldDomeStyle[] LargeShieldStyleOrder =
        {
            ShieldDomeStyle.Vanilla,
            ShieldDomeStyle.Crisp,
            ShieldDomeStyle.Hex,
            ShieldDomeStyle.HexBubble,
            ShieldDomeStyle.Bubble
        };

        internal static int IndexOf<T>(T[] order, T value)
        {
            int index = System.Array.IndexOf(order, value);
            return index < 0 ? 0 : index;
        }

        internal static string[] ShieldStyleLabels(bool withBubble)
        {
            return withBubble
                ? new string[]
                {
                    "VisualTweaks_ShieldDome_StyleVanilla".Translate(),
                    "VisualTweaks_ShieldDome_StyleCrisp".Translate(),
                    "VisualTweaks_ShieldDome_Hex".Translate(),
                    "VisualTweaks_ShieldDome_StyleHexBubble".Translate(),
                    "VisualTweaks_ShieldDome_StyleBubble".Translate()
                }
                : new string[]
                {
                    "VisualTweaks_ShieldDome_StyleVanilla".Translate(),
                    "VisualTweaks_ShieldDome_StyleCrisp".Translate(),
                    "VisualTweaks_ShieldDome_Hex".Translate(),
                    "VisualTweaks_ShieldDome_StyleHexBubble".Translate()
                };
        }

        internal static string[] ShieldStyleTips(bool withBubble)
        {
            return withBubble
                ? new string[]
                {
                    "VisualTweaks_ShieldDome_StyleVanillaTip".Translate(),
                    "VisualTweaks_ShieldDome_StyleCrispTip".Translate(),
                    "VisualTweaks_ShieldDome_HexTip".Translate(),
                    "VisualTweaks_ShieldDome_StyleHexBubbleTip".Translate(),
                    "VisualTweaks_ShieldDome_StyleBubbleTip".Translate()
                }
                : new string[]
                {
                    "VisualTweaks_ShieldDome_StyleVanillaTip".Translate(),
                    "VisualTweaks_ShieldDome_StyleCrispTip".Translate(),
                    "VisualTweaks_ShieldDome_HexTip".Translate(),
                    "VisualTweaks_ShieldDome_StyleHexBubbleTip".Translate()
                };
        }

        // Display order of the hit animations. The panel surface has a third option;
        // the other two surfaces share the flare/brighten pair.
        internal static readonly ShieldImpactStyle[] StandardImpactOrder =
        {
            ShieldImpactStyle.Flare,
            ShieldImpactStyle.Brighten
        };

        internal static readonly ShieldImpactStyle[] HexImpactOrder =
        {
            ShieldImpactStyle.Brighten,
            ShieldImpactStyle.HexWave
        };

        internal static string[] ImpactLabels(bool hexSurface)
        {
            return hexSurface
                ? new string[]
                {
                    "VisualTweaks_ShieldDome_ImpactBrighten".Translate(),
                    "VisualTweaks_ShieldDome_ImpactHexWave".Translate()
                }
                : new string[]
                {
                    "VisualTweaks_ShieldDome_ImpactFlare".Translate(),
                    "VisualTweaks_ShieldDome_ImpactBrighten".Translate()
                };
        }

        internal static string[] ImpactTips(bool hexSurface)
        {
            return hexSurface
                ? new string[]
                {
                    "VisualTweaks_ShieldDome_ImpactBrightenTip".Translate(),
                    "VisualTweaks_ShieldDome_ImpactHexWaveTip".Translate()
                }
                : new string[]
                {
                    "VisualTweaks_ShieldDome_ImpactFlareTip".Translate(),
                    "VisualTweaks_ShieldDome_ImpactBrightenTip".Translate()
                };
        }

        // Display order of the belt's hit reactions.
        internal static readonly PersonalShieldHitStyle[] PersonalHitOrder =
        {
            PersonalShieldHitStyle.Jitter,
            PersonalShieldHitStyle.Brighten,
            PersonalShieldHitStyle.HexWave
        };

        internal static string[] PersonalHitLabels()
        {
            return new string[]
            {
                "VisualTweaks_ShieldDome_PersonalHitJitter".Translate(),
                "VisualTweaks_ShieldDome_PersonalHitBrighten".Translate(),
                "VisualTweaks_ShieldDome_PersonalHitHexWave".Translate()
            };
        }

        internal static string[] PersonalHitTips()
        {
            return new string[]
            {
                "VisualTweaks_ShieldDome_PersonalHitJitterTip".Translate(),
                "VisualTweaks_ShieldDome_PersonalHitBrightenTip".Translate(),
                "VisualTweaks_ShieldDome_PersonalHitHexWaveTip".Translate()
            };
        }

        // Break animation order. The shell gains its panel-loss option; Vanilla is
        // still listed first so the custom animation can be turned off.
        internal static readonly ShieldBreakStyle[] StandardBreakOrder =
        {
            ShieldBreakStyle.Vanilla,
            ShieldBreakStyle.Dissolve
        };

        internal static readonly ShieldBreakStyle[] HexBreakOrder =
        {
            ShieldBreakStyle.Vanilla,
            ShieldBreakStyle.Dissolve,
            ShieldBreakStyle.HexDissipate
        };

        internal static string[] BreakLabels(bool hexSurface)
        {
            return hexSurface
                ? new string[]
                {
                    "VisualTweaks_ShieldDome_BreakVanilla".Translate(),
                    "VisualTweaks_ShieldDome_BreakDissolve".Translate(),
                    "VisualTweaks_ShieldDome_BreakHexDissipate".Translate()
                }
                : new string[]
                {
                    "VisualTweaks_ShieldDome_BreakVanilla".Translate(),
                    "VisualTweaks_ShieldDome_BreakDissolve".Translate()
                };
        }

        internal static string[] BreakTips(bool hexSurface)
        {
            return hexSurface
                ? new string[]
                {
                    "VisualTweaks_ShieldDome_BreakVanillaTip".Translate(),
                    "VisualTweaks_ShieldDome_BreakDissolveTip".Translate(),
                    "VisualTweaks_ShieldDome_BreakHexDissipateTip".Translate()
                }
                : new string[]
                {
                    "VisualTweaks_ShieldDome_BreakVanillaTip".Translate(),
                    "VisualTweaks_ShieldDome_BreakDissolveTip".Translate()
                };
        }

        // Restore animation order. The duration is a separate per-family slider.
        internal static readonly ShieldRestoreStyle[] RestoreOrder =
        {
            ShieldRestoreStyle.None,
            ShieldRestoreStyle.Fade,
            ShieldRestoreStyle.Grow
        };

        internal static string[] RestoreLabels()
        {
            return new string[]
            {
                "VisualTweaks_ShieldDome_RestoreNone".Translate(),
                "VisualTweaks_ShieldDome_RestoreFade".Translate(),
                "VisualTweaks_ShieldDome_RestoreGrow".Translate()
            };
        }

        internal static string[] RestoreTips()
        {
            return new string[]
            {
                "VisualTweaks_ShieldDome_RestoreNoneTip".Translate(),
                "VisualTweaks_ShieldDome_RestoreFadeTip".Translate(),
                "VisualTweaks_ShieldDome_RestoreGrowTip".Translate()
            };
        }

        // Vanish animation order, the mirror of the restore one. Same three slots,
        // with Shrink standing in for Grow.
        internal static readonly ShieldVanishStyle[] VanishOrder =
        {
            ShieldVanishStyle.None,
            ShieldVanishStyle.Fade,
            ShieldVanishStyle.Shrink
        };

        internal static string[] VanishLabels()
        {
            return new string[]
            {
                "VisualTweaks_ShieldDome_VanishNone".Translate(),
                "VisualTweaks_ShieldDome_VanishFade".Translate(),
                "VisualTweaks_ShieldDome_VanishShrink".Translate()
            };
        }

        internal static string[] VanishTips()
        {
            return new string[]
            {
                "VisualTweaks_ShieldDome_VanishNoneTip".Translate(),
                "VisualTweaks_ShieldDome_VanishFadeTip".Translate(),
                "VisualTweaks_ShieldDome_VanishShrinkTip".Translate()
            };
        }

        private static void DoGasTab(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Gas_GroupSwitch".Translate());
            listing.CheckboxLabeled(
                (AOIntegration.StreamlineAvailable
                    ? "VisualTweaks_Gas_ReplaceAOSprites"
                    : "VisualTweaks_Gas_ReplaceVanillaSprites").Translate(),
                ref VisualTweaksSettings.useGasField,
                (AOIntegration.StreamlineAvailable
                    ? "VisualTweaks_Gas_ReplaceTipWithAO"
                    : "VisualTweaks_Gas_ReplaceTipVanilla").Translate());

            if (!GasFieldBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Gas_ShaderMissing".Translate());
            }

            SettingsLayout.Header(listing, "VisualTweaks_Gas_GroupMotion".Translate());

            // Local flow needs AO's per-cell wind snapshot. Without it the renderer
            // always falls back to ambient drift, so the whole choice is hidden rather
            // than offering a switch that can never take effect.
            if (AOIntegration.StreamlineAvailable)
            {
                bool localFlow = VisualTweaksSettings.gasFieldNoiseMode
                    == VisualTweaksSettings.GasNoiseLocalFlow;
                listing.CheckboxLabeled(
                    "VisualTweaks_Gas_LocalFlow".Translate(),
                    ref localFlow,
                    "VisualTweaks_Gas_LocalFlowTip".Translate());
                VisualTweaksSettings.gasFieldNoiseMode = localFlow
                    ? VisualTweaksSettings.GasNoiseLocalFlow
                    : VisualTweaksSettings.GasNoiseAmbient;
            }

            listing.CheckboxLabeled(
                "VisualTweaks_Gas_Smooth".Translate(),
                ref VisualTweaksSettings.gasFieldSmooth,
                "VisualTweaks_Gas_SmoothTip".Translate());
            VisualTweaksSettings.gasFieldSmoothTau = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Gas_SmoothTau".Translate(),
                VisualTweaksSettings.gasFieldSmoothTau,
                VisualTweaksSettings.MinSmoothTau,
                VisualTweaksSettings.MaxSmoothTau,
                "VisualTweaks_Gas_SmoothTauTip".Translate());
            VisualTweaksSettings.gasFieldAnimation = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Gas_Animation".Translate(),
                VisualTweaksSettings.gasFieldAnimation,
                0f,
                2f,
                (AOIntegration.StreamlineAvailable
                    ? "VisualTweaks_Gas_AnimationTipWithAO"
                    : "VisualTweaks_Gas_AnimationTipVanilla").Translate());

            SettingsLayout.Header(listing, "VisualTweaks_Gas_GroupLook".Translate());

            // The two presets only move the four appearance parameters below; every
            // other gas setting keeps whatever the user picked. Labelled because a
            // pair of buttons that silently rewrites sliders needs a caption.
            listing.Label("VisualTweaks_Gas_Presets".Translate());
            int preset = SettingsLayout.ButtonRow(
                listing,
                new string[]
                {
                    "VisualTweaks_Gas_PresetSoft".Translate(),
                    "VisualTweaks_Gas_PresetSharp".Translate()
                });

            if (preset == 0)
            {
                VisualTweaksSettings.gasFieldScale = 1f;
                VisualTweaksSettings.gasFieldBlur = 1f;
                VisualTweaksSettings.gasFieldSharpen = 0f;
                VisualTweaksSettings.gasFieldFaint = 1f;
            }
            else if (preset == 1)
            {
                VisualTweaksSettings.gasFieldScale = 0.5f;
                VisualTweaksSettings.gasFieldBlur = 0f;
                VisualTweaksSettings.gasFieldSharpen = 1f;
                VisualTweaksSettings.gasFieldFaint = 1.5f;
            }

            VisualTweaksSettings.gasFieldScale = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Gas_Scale".Translate(),
                VisualTweaksSettings.gasFieldScale,
                0.5f,
                2f,
                "VisualTweaks_Gas_ScaleTip".Translate());
            VisualTweaksSettings.gasFieldBlur = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Gas_Blur".Translate(),
                VisualTweaksSettings.gasFieldBlur,
                0f,
                1f,
                "VisualTweaks_Gas_BlurTip".Translate());
            VisualTweaksSettings.gasFieldSharpen = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Gas_Sharpen".Translate(),
                VisualTweaksSettings.gasFieldSharpen,
                0f,
                1f,
                "VisualTweaks_Gas_SharpenTip".Translate());
            VisualTweaksSettings.gasFieldFaint = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Gas_Faint".Translate(),
                VisualTweaksSettings.gasFieldFaint,
                0f,
                2f,
                "VisualTweaks_Gas_FaintTip".Translate());
            VisualTweaksSettings.gasFieldOpacity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Gas_Opacity".Translate(),
                VisualTweaksSettings.gasFieldOpacity,
                0.2f,
                3f,
                "VisualTweaks_Gas_OpacityTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Gas_Cloudy".Translate(),
                ref VisualTweaksSettings.gasFieldCloudy,
                "VisualTweaks_Gas_CloudyTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Gas_ReplaceDeadlife".Translate(),
                ref VisualTweaksSettings.gasFieldReplaceDeadlife,
                "VisualTweaks_Gas_ReplaceDeadlifeTip".Translate());
            IsoRim3DDisabledNote(
                listing,
                "VisualTweaks_IsoRim3D_DeadlifeNote",
                "VisualTweaks_IsoRim3D_DeadlifeNoteActive");

            SettingsLayout.Header(listing, "VisualTweaks_Gas_GroupDebug".Translate());
            SettingsLayout.DevModeCheckbox(
                listing,
                "VisualTweaks_Gas_TraceWindows".Translate(),
                ref VisualTweaksSettings.gasFieldTraceWindows,
                "VisualTweaks_Gas_TraceWindowsTip".Translate());
            // Not a DevModeCheckbox: the A/B test must be possible with dev mode off,
            // because dev mode itself changes frame timing.
            listing.CheckboxLabeled(
                "VisualTweaks_Gas_Diagnostics".Translate(),
                ref VisualTweaksSettings.gasFieldDiagnostics,
                "VisualTweaks_Gas_DiagnosticsTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_QueueProbe_Enable".Translate(),
                ref VisualTweaksSettings.renderQueueProbe,
                "VisualTweaks_QueueProbe_EnableTip".Translate());
            if (VisualTweaksSettings.renderQueueProbe)
            {
                SettingsLayout.Note(listing, "VisualTweaks_QueueProbe_Note".Translate());
            }

            // Vacuum leak used to have a tab of its own, but it is another way air is
            // shown moving, and the tab strip was getting crowded. It sits at the bottom
            // of the gas tab so the gas controls keep their place.
            DoLeakSection(listing);

            SettingsLayout.Finish(listing);
        }

        private static void DoRippleTab(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Ripple_GroupSwitch".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Ripple_Enable".Translate(),
                ref VisualTweaksSettings.explosionRippleEnabled,
                "VisualTweaks_Ripple_EnableTip".Translate());

            if (!ExplosionRippleBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Ripple_ShaderMissing".Translate());
            }

            SettingsLayout.Header(listing, "VisualTweaks_Ripple_GroupLook".Translate());
            VisualTweaksSettings.explosionRippleIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Ripple_Intensity".Translate(),
                VisualTweaksSettings.explosionRippleIntensity,
                VisualTweaksSettings.MinRippleIntensity,
                VisualTweaksSettings.MaxRippleIntensity,
                "VisualTweaks_Ripple_IntensityTip".Translate());
            VisualTweaksSettings.explosionRippleRadiusScale = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Ripple_RadiusScale".Translate(),
                VisualTweaksSettings.explosionRippleRadiusScale,
                VisualTweaksSettings.MinRippleRadiusScale,
                VisualTweaksSettings.MaxRippleRadiusScale,
                "VisualTweaks_Ripple_RadiusScaleTip".Translate());
            VisualTweaksSettings.explosionRippleRadiusInfluence = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Ripple_RadiusInfluence".Translate(),
                VisualTweaksSettings.explosionRippleRadiusInfluence,
                0f,
                1f,
                "VisualTweaks_Ripple_RadiusInfluenceTip".Translate());
            VisualTweaksSettings.explosionRippleDuration = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Ripple_Duration".Translate(),
                VisualTweaksSettings.explosionRippleDuration,
                VisualTweaksSettings.MinRippleDuration,
                VisualTweaksSettings.MaxRippleDuration,
                "VisualTweaks_Ripple_DurationTip".Translate());

            DoMechSparkSection(listing);

            DoBuildingImpactSection(listing);

            SettingsLayout.Finish(listing);
        }

        /// <summary>
        /// Every beam visual lives on this tab: the pulse beam replacement (Beam
        /// Repeater), the sweeping beam replacement (Beam Graser), and the ground
        /// heat marks both share. Kept apart from the shockwave tab so the hit
        /// feedback there stays about sparks, debris and blast ripples.
        /// </summary>
        private static void DoBeamTab(Listing_Standard listing)
        {
            DoBeamSection(listing);

            DoPulseCompatBeamSection(listing);

            DoVgeBeamSection(listing);

            DoVwelBeamSection(listing);

            DoGraserBeamSection(listing);

            DoOrbitalBeamSection(listing);

            DoHeatMarkSection(listing);

            SettingsLayout.Finish(listing);
        }

        /// <summary>
        /// XML-configured third-party pulse beam defs (PulseBeamCompatDef,
        /// currently Fray of the Fog's three active beam defs). Hidden when none
        /// of the configured defs resolve. Only the on/off switch is exposed:
        /// width, hue, timing, sandwich opt-in and ground marks live in each
        /// def's XML config entry.
        /// </summary>
        private static void DoPulseCompatBeamSection(Listing_Standard listing)
        {
            if (!PulseBeamBridge.Available)
            {
                return;
            }

            SettingsLayout.Header(listing, "VisualTweaks_PulseCompatBeam_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_PulseCompatBeam_Enable".Translate(),
                ref VisualTweaksSettings.pulseCompatBeamEnabled,
                "VisualTweaks_PulseCompatBeam_EnableTip".Translate());

            if (!BeamBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Beam_ShaderMissing".Translate());
            }
        }

        /// <summary>
        /// Dedicated section for VGE's own beam defs: the ship-mounted
        /// artillery pulse beam (Chapter 1, also reused by Chapter 2's emitter
        /// and caster) and Chapter 2's enemy sustained anticraft beam. Hidden
        /// when no VGE beam def is loaded (the compat has nothing to replace
        /// then). The pulse beam uses the Beam Repeater pulse shader above; the
        /// sustained anticraft beam borrows the Beam Graser sweep shader and
        /// its sliders (see DoGraserBeamSection) so it reads as this mod's
        /// sustained cutting beam. Only the on/off switch is VGE's own, because
        /// VGE owns separate defs, lifespans and cross-map geometry.
        /// </summary>
        private static void DoVgeBeamSection(Listing_Standard listing)
        {
            if (!VgeBeamBridge.Available)
            {
                return;
            }

            SettingsLayout.Header(listing, "VisualTweaks_VgeBeam_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_VgeBeam_Enable".Translate(),
                ref VisualTweaksSettings.vgeBeamEnabled,
                "VisualTweaks_VgeBeam_EnableTip".Translate());

            if (!BeamBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Beam_ShaderMissing".Translate());
            }
        }

        /// <summary>
        /// VEF's laser beams (Vanilla Weapons Expanded - Laser and any other mod
        /// using VEF.Weapons.LaserBeamGraphic) share the pulse-beam shader but
        /// keep each def's own colour. Hidden when the VEF laser type is not
        /// loaded. Only the on/off switch is exposed: the beam's lifetime and
        /// envelope come from VEF's def and the graphic's own clock.
        /// </summary>
        private static void DoVwelBeamSection(Listing_Standard listing)
        {
            if (!VwelBeamBridge.Available)
            {
                return;
            }

            SettingsLayout.Header(listing, "VisualTweaks_VwelBeam_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_VwelBeam_Enable".Translate(),
                ref VisualTweaksSettings.vwelBeamEnabled,
                "VisualTweaks_VwelBeam_EnableTip".Translate());

            if (!BeamBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Beam_ShaderMissing".Translate());
            }
        }

        /// <summary>
        /// Mechanoid impact sparks share the shockwave tab: both are combat hit
        /// feedback, and a player tuning one is usually tuning the other.
        /// </summary>
        private static void DoMechSparkSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_MechSpark_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_MechSpark_Enable".Translate(),
                ref VisualTweaksSettings.mechSparkEnabled,
                "VisualTweaks_MechSpark_EnableTip".Translate());

            if (!MechSparkBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_MechSpark_ShaderMissing".Translate());
            }

            IsoRim3DDisabledNote(
                listing,
                "VisualTweaks_IsoRim3D_DisabledNote",
                "VisualTweaks_IsoRim3D_DisabledNoteActive");

            VisualTweaksSettings.mechSparkIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_MechSpark_Intensity".Translate(),
                VisualTweaksSettings.mechSparkIntensity,
                VisualTweaksSettings.MinMechSparkIntensity,
                VisualTweaksSettings.MaxMechSparkIntensity,
                "VisualTweaks_MechSpark_IntensityTip".Translate());
            VisualTweaksSettings.mechSparkDuration = SettingsLayout.Slider(
                listing,
                "VisualTweaks_MechSpark_Duration".Translate(),
                VisualTweaksSettings.mechSparkDuration,
                VisualTweaksSettings.MinMechSparkDuration,
                VisualTweaksSettings.MaxMechSparkDuration,
                "VisualTweaks_MechSpark_DurationTip".Translate());
            VisualTweaksSettings.mechSparkSize = SettingsLayout.Slider(
                listing,
                "VisualTweaks_MechSpark_Size".Translate(),
                VisualTweaksSettings.mechSparkSize,
                VisualTweaksSettings.MinMechSparkSize,
                VisualTweaksSettings.MaxMechSparkSize,
                "VisualTweaks_MechSpark_SizeTip".Translate());
            VisualTweaksSettings.mechSparkDirection = SettingsLayout.Slider(
                listing,
                "VisualTweaks_MechSpark_Direction".Translate(),
                VisualTweaksSettings.mechSparkDirection,
                VisualTweaksSettings.MinMechSparkDirection,
                VisualTweaksSettings.MaxMechSparkDirection,
                "VisualTweaks_MechSpark_DirectionTip".Translate());
            VisualTweaksSettings.mechSparkCountMin = Mathf.RoundToInt(SettingsLayout.Slider(
                listing,
                "VisualTweaks_MechSpark_CountMin".Translate(),
                VisualTweaksSettings.mechSparkCountMin,
                VisualTweaksSettings.MinMechSparkCount,
                VisualTweaksSettings.MaxMechSparkCount,
                "VisualTweaks_MechSpark_CountMinTip".Translate(),
                step: 1f));
            VisualTweaksSettings.mechSparkCountMax = Mathf.RoundToInt(SettingsLayout.Slider(
                listing,
                "VisualTweaks_MechSpark_CountMax".Translate(),
                VisualTweaksSettings.mechSparkCountMax,
                VisualTweaksSettings.MinMechSparkCount,
                VisualTweaksSettings.MaxMechSparkCount,
                "VisualTweaks_MechSpark_CountMaxTip".Translate(),
                step: 1f));
        }

        /// <summary>
        /// Building-impact debris shares the combat tab with the sparks: both are
        /// hit feedback, one for metal bodies, one for walls and buildings.
        /// </summary>
        private static void DoBuildingImpactSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_BuildingImpact_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_BuildingImpact_Enable".Translate(),
                ref VisualTweaksSettings.buildingImpactEnabled,
                "VisualTweaks_BuildingImpact_EnableTip".Translate());

            if (!BuildingImpactBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_BuildingImpact_ShaderMissing".Translate());
            }

            IsoRim3DDisabledNote(
                listing,
                "VisualTweaks_IsoRim3D_DisabledNote",
                "VisualTweaks_IsoRim3D_DisabledNoteActive");

            VisualTweaksSettings.buildingImpactIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_BuildingImpact_Intensity".Translate(),
                VisualTweaksSettings.buildingImpactIntensity,
                VisualTweaksSettings.MinBuildingImpactIntensity,
                VisualTweaksSettings.MaxBuildingImpactIntensity,
                "VisualTweaks_BuildingImpact_IntensityTip".Translate());
            VisualTweaksSettings.buildingImpactDuration = SettingsLayout.Slider(
                listing,
                "VisualTweaks_BuildingImpact_Duration".Translate(),
                VisualTweaksSettings.buildingImpactDuration,
                VisualTweaksSettings.MinBuildingImpactDuration,
                VisualTweaksSettings.MaxBuildingImpactDuration,
                "VisualTweaks_BuildingImpact_DurationTip".Translate());
            VisualTweaksSettings.buildingImpactSize = SettingsLayout.Slider(
                listing,
                "VisualTweaks_BuildingImpact_Size".Translate(),
                VisualTweaksSettings.buildingImpactSize,
                VisualTweaksSettings.MinBuildingImpactSize,
                VisualTweaksSettings.MaxBuildingImpactSize,
                "VisualTweaks_BuildingImpact_SizeTip".Translate());
            VisualTweaksSettings.buildingImpactCountMin = Mathf.RoundToInt(SettingsLayout.Slider(
                listing,
                "VisualTweaks_BuildingImpact_CountMin".Translate(),
                VisualTweaksSettings.buildingImpactCountMin,
                VisualTweaksSettings.MinBuildingImpactCount,
                VisualTweaksSettings.MaxBuildingImpactCount,
                "VisualTweaks_BuildingImpact_CountMinTip".Translate(),
                step: 1f));
            VisualTweaksSettings.buildingImpactCountMax = Mathf.RoundToInt(SettingsLayout.Slider(
                listing,
                "VisualTweaks_BuildingImpact_CountMax".Translate(),
                VisualTweaksSettings.buildingImpactCountMax,
                VisualTweaksSettings.MinBuildingImpactCount,
                VisualTweaksSettings.MaxBuildingImpactCount,
                "VisualTweaks_BuildingImpact_CountMaxTip".Translate(),
                step: 1f));
            VisualTweaksSettings.buildingImpactSmoke = SettingsLayout.Slider(
                listing,
                "VisualTweaks_BuildingImpact_Smoke".Translate(),
                VisualTweaksSettings.buildingImpactSmoke,
                VisualTweaksSettings.MinBuildingImpactSmoke,
                VisualTweaksSettings.MaxBuildingImpactSmoke,
                "VisualTweaks_BuildingImpact_SmokeTip".Translate());
            VisualTweaksSettings.buildingImpactMinDamage = SettingsLayout.Slider(
                listing,
                "VisualTweaks_BuildingImpact_MinDamage".Translate(),
                VisualTweaksSettings.buildingImpactMinDamage,
                VisualTweaksSettings.MinBuildingImpactMinDamage,
                VisualTweaksSettings.MaxBuildingImpactMinDamage,
                "VisualTweaks_BuildingImpact_MinDamageTip".Translate());
        }

        /// <summary>
        /// Procedural beam visual for the Beam Repeater. Lives on the Beam tab
        /// together with the sweeping beam and the shared heat marks. The sliders
        /// mirror the knobs in Tools/BeamPreview.html; the remaining energy-structure
        /// constants stay fixed at the preview defaults in BeamRenderer until
        /// someone actually needs to tune them.
        /// </summary>
        private static void DoBeamSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Beam_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Beam_Enable".Translate(),
                ref VisualTweaksSettings.beamEnabled,
                "VisualTweaks_Beam_EnableTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Beam_TrackTargets".Translate(),
                ref VisualTweaksSettings.beamTrackTargets,
                "VisualTweaks_Beam_TrackTargetsTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Beam_RandomLanding".Translate(),
                ref VisualTweaksSettings.beamRandomLanding,
                "VisualTweaks_Beam_RandomLandingTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Beam_HeatMark".Translate(),
                ref VisualTweaksSettings.beamHeatMarkEnabled,
                "VisualTweaks_Beam_HeatMarkTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Beam_ScorchMark".Translate(),
                ref VisualTweaksSettings.beamScorchMarkEnabled,
                "VisualTweaks_Beam_ScorchMarkTip".Translate());

            if (!BeamBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Beam_ShaderMissing".Translate());
            }

            VisualTweaksSettings.beamIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Beam_Intensity".Translate(),
                VisualTweaksSettings.beamIntensity,
                VisualTweaksSettings.MinBeamIntensity,
                VisualTweaksSettings.MaxBeamIntensity,
                "VisualTweaks_Beam_IntensityTip".Translate());
            VisualTweaksSettings.beamDuration = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Beam_Duration".Translate(),
                VisualTweaksSettings.beamDuration,
                VisualTweaksSettings.MinBeamDuration,
                VisualTweaksSettings.MaxBeamDuration,
                "VisualTweaks_Beam_DurationTip".Translate());
            VisualTweaksSettings.beamCoreWidth = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Beam_CoreWidth".Translate(),
                VisualTweaksSettings.beamCoreWidth,
                VisualTweaksSettings.MinBeamCoreWidth,
                VisualTweaksSettings.MaxBeamCoreWidth,
                "VisualTweaks_Beam_CoreWidthTip".Translate(),
                step: 0.002f,
                valueText: VisualTweaksSettings.beamCoreWidth.ToString("0.000"));
            VisualTweaksSettings.beamHaloWidth = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Beam_HaloWidth".Translate(),
                VisualTweaksSettings.beamHaloWidth,
                VisualTweaksSettings.MinBeamHaloWidth,
                VisualTweaksSettings.MaxBeamHaloWidth,
                "VisualTweaks_Beam_HaloWidthTip".Translate());
            VisualTweaksSettings.beamMuzzleSize = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Beam_MuzzleSize".Translate(),
                VisualTweaksSettings.beamMuzzleSize,
                VisualTweaksSettings.MinBeamMuzzleSize,
                VisualTweaksSettings.MaxBeamMuzzleSize,
                "VisualTweaks_Beam_MuzzleSizeTip".Translate());
            VisualTweaksSettings.beamImpactSize = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Beam_ImpactSize".Translate(),
                VisualTweaksSettings.beamImpactSize,
                VisualTweaksSettings.MinBeamImpactSize,
                VisualTweaksSettings.MaxBeamImpactSize,
                "VisualTweaks_Beam_ImpactSizeTip".Translate());

            listing.Label("VisualTweaks_Beam_Palette".Translate());
            int palette = (int)VisualTweaksSettings.beamPalette;
            int picked = SettingsLayout.RadioRow(
                listing,
                new string[]
                {
                    "VisualTweaks_Beam_Palette_Cyan".Translate(),
                    "VisualTweaks_Beam_Palette_Gamma".Translate(),
                    "VisualTweaks_Beam_Palette_Violet".Translate(),
                    "VisualTweaks_Beam_Palette_Gold".Translate()
                },
                palette,
                new string[]
                {
                    "VisualTweaks_Beam_Palette_CyanTip".Translate(),
                    "VisualTweaks_Beam_Palette_GammaTip".Translate(),
                    "VisualTweaks_Beam_Palette_VioletTip".Translate(),
                    "VisualTweaks_Beam_Palette_GoldTip".Translate()
                });
            if (picked != palette && picked >= 0 && picked <= (int)BeamPalette.Gold)
            {
                VisualTweaksSettings.beamPalette = (BeamPalette)picked;
            }
        }

        /// <summary>
        /// Procedural sweeping-beam visual for the Beam Graser (Mote_GraserBeamBase).
        /// Completely separate from the Beam Repeater section above: the sweep has
        /// its own lifecycle (driven by Mote.Alpha), colour scheme (the Mote's real
        /// colour as core, halo hue derived from it) and welding-arc flash, so each
        /// beam can be replaced or tuned without touching the other. The same shader
        /// and sliders also style VGE Chapter 2's sustained anticraft beam
        /// (VGE_Mote_AnticraftBeam), which is a 10 s static beam; it is enabled by the
        /// VGE switch, not the Graser switch. The ground heat marks all beams share
        /// live in DoHeatMarkSection below.
        /// </summary>
        private static void DoGraserBeamSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Graser_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Graser_Enable".Translate(),
                ref VisualTweaksSettings.graserBeamEnabled,
                "VisualTweaks_Graser_EnableTip".Translate());

            if (!GraserBeamBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Graser_ShaderMissing".Translate());
            }

            VisualTweaksSettings.graserIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Graser_Intensity".Translate(),
                VisualTweaksSettings.graserIntensity,
                VisualTweaksSettings.MinGraserIntensity,
                VisualTweaksSettings.MaxGraserIntensity,
                "VisualTweaks_Graser_IntensityTip".Translate());
            VisualTweaksSettings.graserCoreWidth = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Graser_CoreWidth".Translate(),
                VisualTweaksSettings.graserCoreWidth,
                VisualTweaksSettings.MinGraserCoreWidth,
                VisualTweaksSettings.MaxGraserCoreWidth,
                "VisualTweaks_Graser_CoreWidthTip".Translate(),
                step: 0.002f,
                valueText: VisualTweaksSettings.graserCoreWidth.ToString("0.000"));
            VisualTweaksSettings.graserSheathWidth = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Graser_SheathWidth".Translate(),
                VisualTweaksSettings.graserSheathWidth,
                VisualTweaksSettings.MinGraserSheathWidth,
                VisualTweaksSettings.MaxGraserSheathWidth,
                "VisualTweaks_Graser_SheathWidthTip".Translate(),
                step: 0.005f,
                valueText: VisualTweaksSettings.graserSheathWidth.ToString("0.000"));
            VisualTweaksSettings.graserHaloWidth = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Graser_HaloWidth".Translate(),
                VisualTweaksSettings.graserHaloWidth,
                VisualTweaksSettings.MinGraserHaloWidth,
                VisualTweaksSettings.MaxGraserHaloWidth,
                "VisualTweaks_Graser_HaloWidthTip".Translate());
            VisualTweaksSettings.graserMuzzleSize = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Graser_MuzzleSize".Translate(),
                VisualTweaksSettings.graserMuzzleSize,
                VisualTweaksSettings.MinGraserMuzzleSize,
                VisualTweaksSettings.MaxGraserMuzzleSize,
                "VisualTweaks_Graser_MuzzleSizeTip".Translate());
            VisualTweaksSettings.graserImpactSize = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Graser_ImpactSize".Translate(),
                VisualTweaksSettings.graserImpactSize,
                VisualTweaksSettings.MinGraserImpactSize,
                VisualTweaksSettings.MaxGraserImpactSize,
                "VisualTweaks_Graser_ImpactSizeTip".Translate());

            SettingsLayout.SubHeader(listing, "VisualTweaks_Graser_SubArc".Translate());

            VisualTweaksSettings.graserArcSize = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Graser_ArcSize".Translate(),
                VisualTweaksSettings.graserArcSize,
                VisualTweaksSettings.MinGraserArcSize,
                VisualTweaksSettings.MaxGraserArcSize,
                "VisualTweaks_Graser_ArcSizeTip".Translate());
            VisualTweaksSettings.graserArcGain = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Graser_ArcGain".Translate(),
                VisualTweaksSettings.graserArcGain,
                VisualTweaksSettings.MinGraserArcGain,
                VisualTweaksSettings.MaxGraserArcGain,
                "VisualTweaks_Graser_ArcGainTip".Translate());
        }

        /// <summary>
        /// Procedural orbital-strike beam for the vanilla CompOrbitalBeam
        /// (PowerBeam / Bombardment). Completely separate from the pulse beam
        /// and Graser sweep sections above: its own switch, sliders and shader;
        /// no shared settings with the pulse beam.
        /// </summary>
        private static void DoOrbitalBeamSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Orbital_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Orbital_Enable".Translate(),
                ref VisualTweaksSettings.orbitalBeamEnabled,
                "VisualTweaks_Orbital_EnableTip".Translate());

            if (!OrbitalBeamBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Orbital_ShaderMissing".Translate());
            }

            VisualTweaksSettings.orbitalBeamIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Orbital_Intensity".Translate(),
                VisualTweaksSettings.orbitalBeamIntensity,
                VisualTweaksSettings.MinOrbitalBeamIntensity,
                VisualTweaksSettings.MaxOrbitalBeamIntensity,
                "VisualTweaks_Orbital_IntensityTip".Translate());
            VisualTweaksSettings.orbitalBeamFlow = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Orbital_Flow".Translate(),
                VisualTweaksSettings.orbitalBeamFlow,
                VisualTweaksSettings.MinOrbitalBeamFlow,
                VisualTweaksSettings.MaxOrbitalBeamFlow,
                "VisualTweaks_Orbital_FlowTip".Translate());

            listing.CheckboxLabeled(
                "VisualTweaks_Orbital_HeatHaze".Translate(),
                ref VisualTweaksSettings.orbitalBeamHeatHazeEnabled,
                "VisualTweaks_Orbital_HeatHazeTip".Translate());
            VisualTweaksSettings.orbitalBeamHeatHazeStrength = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Orbital_HeatHazeStrength".Translate(),
                VisualTweaksSettings.orbitalBeamHeatHazeStrength,
                VisualTweaksSettings.MinOrbitalBeamHeatHaze,
                VisualTweaksSettings.MaxOrbitalBeamHeatHaze,
                "VisualTweaks_Orbital_HeatHazeStrengthTip".Translate());
            VisualTweaksSettings.orbitalBeamHeatHazeAmplitude = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Orbital_HeatHazeAmplitude".Translate(),
                VisualTweaksSettings.orbitalBeamHeatHazeAmplitude,
                VisualTweaksSettings.MinOrbitalBeamHeatHaze,
                VisualTweaksSettings.MaxOrbitalBeamHeatHaze,
                "VisualTweaks_Orbital_HeatHazeAmplitudeTip".Translate());
        }

        /// <summary>
        /// Shared ground heat marks: the sweeping beam's trail and the pulse
        /// beam's optional single impact mark both draw from this one layer and
        /// share these appearance settings, so they get their own section rather
        /// than living under either beam's replacement switch.
        /// </summary>
        private static void DoHeatMarkSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_HeatMark_Group".Translate());
            SettingsLayout.Note(listing, "VisualTweaks_HeatMark_Note".Translate());
            IsoRim3DDisabledNote(
                listing,
                "VisualTweaks_IsoRim3D_DisabledNote",
                "VisualTweaks_IsoRim3D_DisabledNoteActive");

            listing.CheckboxLabeled(
                "VisualTweaks_HeatMark_AbovePlants".Translate(),
                ref VisualTweaksSettings.heatMarkAbovePlants,
                "VisualTweaks_HeatMark_AbovePlantsTip".Translate());

            VisualTweaksSettings.heatMarkSize = SettingsLayout.Slider(
                listing,
                "VisualTweaks_HeatMark_Size".Translate(),
                VisualTweaksSettings.heatMarkSize,
                VisualTweaksSettings.MinHeatMarkSize,
                VisualTweaksSettings.MaxHeatMarkSize,
                "VisualTweaks_HeatMark_SizeTip".Translate());
            VisualTweaksSettings.heatMarkCool = SettingsLayout.Slider(
                listing,
                "VisualTweaks_HeatMark_Cool".Translate(),
                VisualTweaksSettings.heatMarkCool,
                VisualTweaksSettings.MinHeatMarkCool,
                VisualTweaksSettings.MaxHeatMarkCool,
                "VisualTweaks_HeatMark_CoolTip".Translate());
            VisualTweaksSettings.heatMarkGain = SettingsLayout.Slider(
                listing,
                "VisualTweaks_HeatMark_Gain".Translate(),
                VisualTweaksSettings.heatMarkGain,
                VisualTweaksSettings.MinHeatMarkGain,
                VisualTweaksSettings.MaxHeatMarkGain,
                "VisualTweaks_HeatMark_GainTip".Translate());
        }

        /// <summary>
        /// Every shield visual lives here, ordered by what the player is configuring:
        /// the hit ripple first, then the two replacement switches, the projector dome
        /// and the personal belt. Each style section is hidden while its own switch
        /// is off.
        /// </summary>
        private static void DoShieldTab(Listing_Standard listing)
        {
            DrawShieldRippleSection(listing);

            SettingsLayout.Header(listing, "VisualTweaks_Shield_GroupCommon".Translate());

            listing.CheckboxLabeled(
                "VisualTweaks_ShieldLarge_Enable".Translate(),
                ref VisualTweaksSettings.replaceLargeShields,
                "VisualTweaks_ShieldLarge_EnableTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldPersonal_Enable".Translate(),
                ref VisualTweaksSettings.replacePersonalShields,
                "VisualTweaks_ShieldPersonal_EnableTip".Translate());

            // VEF's repulsors are a third family: a different comp in a different
            // assembly, so the vanilla-only switches cannot govern them. The group is
            // hidden entirely when VEF is not loaded; its look follows the large
            // shield style below.
            if (VefRepulsorShieldCompat.Available)
            {
                listing.CheckboxLabeled(
                    "VisualTweaks_ShieldRepulsor_Enable".Translate(),
                    ref VisualTweaksSettings.replaceRepulsorShields,
                    "VisualTweaks_ShieldRepulsor_EnableTip".Translate());

                if (VisualTweaksSettings.replaceRepulsorShields)
                {
                    VisualTweaksSettings.repulsorShieldOpacity = SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldRepulsor_Opacity".Translate(),
                        VisualTweaksSettings.repulsorShieldOpacity,
                        VisualTweaksSettings.MinRepulsorShieldOpacity,
                        VisualTweaksSettings.MaxRepulsorShieldOpacity,
                        "VisualTweaks_ShieldRepulsor_OpacityTip".Translate());
                }
            }

            // VEF's bubble comp is the personal counterpart of the repulsor comp: a
            // different type in a different assembly, so a separate switch. Its look
            // follows the personal section below, which stays visible while either it
            // or the vanilla belts are drawing.
            if (VefShieldBubbleCompat.Available)
            {
                listing.CheckboxLabeled(
                    "VisualTweaks_ShieldBubble_Enable".Translate(),
                    ref VisualTweaksSettings.replaceVefShieldBubbles,
                    "VisualTweaks_ShieldBubble_EnableTip".Translate());
            }

            // The hediff-granted family is drawn from Pawn.DrawAt instead of a comp's
            // PostDraw, so it is its own switch even though it shares the personal look.
            if (VefHediffShieldCompat.Available)
            {
                listing.CheckboxLabeled(
                    "VisualTweaks_ShieldHediff_Enable".Translate(),
                    ref VisualTweaksSettings.replaceVefHediffShields,
                    "VisualTweaks_ShieldHediff_EnableTip".Translate());
            }

            // VEF's shield field worn as apparel. The same comp as the repulsors, but
            // drawn from CompDrawWornExtras onto a pawn, so it is a personal shield and
            // gets its own switch next to the other personal families.
            if (VefRepulsorShieldCompat.WornAvailable)
            {
                listing.CheckboxLabeled(
                    "VisualTweaks_ShieldApparel_Enable".Translate(),
                    ref VisualTweaksSettings.replaceVefApparelShields,
                    "VisualTweaks_ShieldApparel_EnableTip".Translate());
            }

            listing.CheckboxLabeled(
                "VisualTweaks_ShieldAlways_Enable".Translate(),
                ref VisualTweaksSettings.alwaysShowShields,
                "VisualTweaks_ShieldAlways_EnableTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Shield_PauseWhenPaused".Translate(),
                ref VisualTweaksSettings.shieldPauseWhenPaused,
                "VisualTweaks_Shield_PauseWhenPausedTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldOverride_Enable".Translate(),
                ref VisualTweaksSettings.shieldOverrideGizmo,
                "VisualTweaks_ShieldOverride_EnableTip".Translate());
            DrawShieldOverrideManagement(listing);

            // Each family owns its surface, style and break choices. Turning one off
            // hides only that section and leaves the other drawing untouched. The
            // three VEF families share the matching vanilla section — repulsors follow
            // the large-shield controls, bubbles and hediff shields the personal ones —
            // so those sections stay visible while any member of the pair is drawing.
            bool repulsorDrawing = VefRepulsorShieldCompat.Available
                && VisualTweaksSettings.replaceRepulsorShields;
            bool bubbleDrawing = VefShieldBubbleCompat.Available
                && VisualTweaksSettings.replaceVefShieldBubbles;
            bool hediffDrawing = VefHediffShieldCompat.Available
                && VisualTweaksSettings.replaceVefHediffShields;
            bool apparelDrawing = VefRepulsorShieldCompat.WornAvailable
                && VisualTweaksSettings.replaceVefApparelShields;

            if (VisualTweaksSettings.replaceLargeShields || repulsorDrawing)
            {
                DrawDomeSection(listing);
            }

            if (VisualTweaksSettings.replacePersonalShields
                || bubbleDrawing
                || hediffDrawing
                || apparelDrawing)
            {
                DrawPersonalSection(listing);
            }

            if (VisualTweaksSettings.replaceLargeShields
                || VisualTweaksSettings.replacePersonalShields
                || repulsorDrawing
                || bubbleDrawing
                || hediffDrawing
                || apparelDrawing)
            {
                DrawHexColorSection(listing);
            }

            if (!VisualTweaksSettings.replaceLargeShields
                && !VisualTweaksSettings.replacePersonalShields
                && !repulsorDrawing
                && !bubbleDrawing
                && !hediffDrawing
                && !apparelDrawing)
            {
                SettingsLayout.Note(
                    listing,
                    "VisualTweaks_ShieldDome_OffNote".Translate());
            }

            SettingsLayout.Finish(listing);
        }

        /// <summary>
        /// Shared by both lattice surfaces. The per-shield window can override
        /// either switch for one object.
        /// </summary>
        private static void DrawHexColorSection(Listing_Standard listing)
        {
            SettingsLayout.Header(
                listing,
                "VisualTweaks_ShieldHexColor_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldHexColor_LineFollows".Translate(),
                ref VisualTweaksSettings.hexLineFollowsShieldColor,
                "VisualTweaks_ShieldHexColor_LineFollowsTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldHexColor_FacesFollow".Translate(),
                ref VisualTweaksSettings.hexImpactFacesFollowShieldColor,
                "VisualTweaks_ShieldHexColor_FacesFollowTip".Translate());
            SettingsLayout.Note(
                listing,
                "VisualTweaks_ShieldHexColor_Note".Translate());
        }

        /// <summary>
        /// Counts and clears both layers, and keeps them visibly separate because they
        /// live in different places: object records are part of the current save, type
        /// records are mod settings that apply to every colony. Kept next to the gizmo
        /// switch because all three answer the same question -- how much customisation
        /// is currently on screen.
        /// </summary>
        private static void DrawShieldOverrideManagement(Listing_Standard listing)
        {
            int count = ShieldOverrideGameComponent.CountActive();
            int typeCount = VisualTweaksSettings.CountShieldTypeOverrides();
            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldOverride_ManageGroup".Translate());
            SettingsLayout.Note(
                listing,
                "VisualTweaks_ShieldOverride_Count".Translate(count));
            SettingsLayout.Note(
                listing,
                "VisualTweaks_ShieldOverride_TypeCount".Translate(typeCount));

            bool previous = GUI.enabled;
            float width = (listing.ColumnWidth - SettingsLayout.ButtonRowGap) / 2f;
            Rect row = listing.GetRect(SettingsLayout.ButtonRowHeight);
            Rect objects = new Rect(row.x, row.y, width, row.height);
            Rect types = new Rect(
                row.xMax - width,
                row.y,
                width,
                row.height);

            GUI.enabled = previous && count > 0;
            if (Widgets.ButtonText(
                    objects,
                    "VisualTweaks_ShieldOverride_ClearObjects".Translate()))
            {
                Find.WindowStack?.Add(
                    Dialog_MessageBox.CreateConfirmation(
                        "VisualTweaks_ShieldOverride_ClearObjectsConfirm".Translate(),
                        delegate { ShieldOverrideGameComponent.ClearAll(); },
                        destructive: true));
            }

            GUI.enabled = previous && typeCount > 0;
            if (Widgets.ButtonText(
                    types,
                    "VisualTweaks_ShieldOverride_ClearTypes".Translate()))
            {
                Find.WindowStack?.Add(
                    Dialog_MessageBox.CreateConfirmation(
                        "VisualTweaks_ShieldOverride_ClearTypesConfirm".Translate(),
                        delegate
                        {
                            VisualTweaksSettings.ClearShieldTypeOverrides();
                            VisualTweaksSettings.PersistShieldTypeOverrides();
                        },
                        destructive: true));
            }

            GUI.enabled = previous;
            listing.Gap(SettingsLayout.RowGap);
        }

        /// <summary>Feedback on the shield surface; independent of the shockwave tab.</summary>
        private static void DrawShieldRippleSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_ShieldRipple_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldRipple_Enable".Translate(),
                ref VisualTweaksSettings.shieldRippleEnabled,
                "VisualTweaks_ShieldRipple_EnableTip".Translate());
            VisualTweaksSettings.shieldRippleIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldRipple_Intensity".Translate(),
                VisualTweaksSettings.shieldRippleIntensity,
                VisualTweaksSettings.MinShieldRippleIntensity,
                VisualTweaksSettings.MaxShieldRippleIntensity,
                "VisualTweaks_ShieldRipple_IntensityTip".Translate());
            VisualTweaksSettings.shieldRippleDuration = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldRipple_Duration".Translate(),
                VisualTweaksSettings.shieldRippleDuration,
                VisualTweaksSettings.MinShieldRippleDuration,
                VisualTweaksSettings.MaxShieldRippleDuration,
                "VisualTweaks_ShieldRipple_DurationTip".Translate());
            VisualTweaksSettings.shieldRippleDamageScale = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldRipple_DamageScale".Translate(),
                VisualTweaksSettings.shieldRippleDamageScale,
                VisualTweaksSettings.MinShieldRippleDamageScale,
                VisualTweaksSettings.MaxShieldRippleDamageScale,
                "VisualTweaks_ShieldRipple_DamageScaleTip".Translate());

            // Scope, not tuning: the family the settings above apply to.
            if (VefShieldBubbleCompat.Available || VefRepulsorShieldCompat.WornAvailable)
            {
                listing.Gap(SettingsLayout.RowGap);
                listing.CheckboxLabeled(
                    "VisualTweaks_ShieldRipple_BigPersonal".Translate(),
                    ref VisualTweaksSettings.shieldRippleOnBigPersonal,
                    "VisualTweaks_ShieldRipple_BigPersonalTip".Translate());
            }
        }

        /// <summary>
        /// Projector domes. The surface row picks the drawing; the sliders below it
        /// belong to that surface, and impact and break are independent choices.
        /// </summary>
        private static void DrawDomeSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_ShieldDome_Group".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldLarge_VanillaOnly".Translate(),
                ref VisualTweaksSettings.largeShieldsVanillaOnly);
            SettingsLayout.SubHeader(listing, "VisualTweaks_ShieldDome_LookGroup".Translate());

            listing.Label("VisualTweaks_ShieldDome_DomeStyle".Translate());
            int styleIndex = IndexOf(
                LargeShieldStyleOrder,
                VisualTweaksSettings.shieldDomeStyle);
            int pickedStyle = SettingsLayout.RadioRows(
                listing,
                ShieldStyleLabels(true),
                styleIndex,
                ShieldStyleTips(true),
                3);
            if (pickedStyle != styleIndex)
            {
                VisualTweaksSettings.shieldDomeStyle =
                    LargeShieldStyleOrder[pickedStyle];
            }

            // Cheap when already baked, and the one-off bake belongs in the settings
            // window rather than on the first shield drawn after a style switch.
            BakeHexIfNewlyDrawn();

            if (VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Hex)
            {
                DrawHexPanelSliders(listing, false);
                DrawHexDensity(listing, false);
            }
            else if (VisualTweaksSettings.shieldDomeStyle
                == ShieldDomeStyle.HexBubble)
            {
                DrawHexBubbleSettings(listing, false);
            }
            else if (VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Vanilla
                || VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Bubble)
            {
                SettingsLayout.Note(
                    listing,
                    "VisualTweaks_ShieldDome_VanillaNote".Translate());
            }
            else
            {
                DrawRidgeSliders(listing, false);
            }

            // Shared by both lattice styles, so it follows their whole block
            // rather than splitting the line / density / bake sequence apart.
            if (VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Hex
                || VisualTweaksSettings.shieldDomeStyle
                    == ShieldDomeStyle.HexBubble)
            {
                DrawHexCenterAperture(listing, false);
            }

            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_ImpactGroup".Translate());
            DrawDomeImpactChoice(listing);
            VisualTweaksSettings.shieldImpactTicks = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_ImpactDuration".Translate(),
                VisualTweaksSettings.shieldImpactTicks,
                VisualTweaksSettings.MinShieldImpactTicks,
                VisualTweaksSettings.MaxShieldImpactTicks,
                "VisualTweaks_ShieldDome_ImpactDurationTip".Translate(),
                step: 1f);
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldDome_DisableHitDust".Translate(),
                ref VisualTweaksSettings.largeShieldDisableHitDust,
                "VisualTweaks_ShieldDome_DisableHitDustTip".Translate());

            // Repulsors are the only large shields that spawn a hit flash; vanilla
            // interceptors do not, so the switch would have nothing to act on without
            // VEF and is hidden in that case.
            if (VefRepulsorShieldCompat.Available)
            {
                listing.CheckboxLabeled(
                    "VisualTweaks_ShieldDome_DisableHitFlash".Translate(),
                    ref VisualTweaksSettings.repulsorDisableHitFlash,
                    "VisualTweaks_ShieldDome_DisableHitFlashTip".Translate());
            }

            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_BreakGroup".Translate());
            DrawBreakChoice(listing, false);

            if (VisualTweaksSettings.CurrentShieldBreakStyle
                != ShieldBreakStyle.Vanilla)
            {
                DrawDissolveSliders(listing, false);
                DrawHexBreakJitter(listing, false);
            }

            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_VanishGroup".Translate());
            DrawVanishChoice(listing, false);
            if (VisualTweaksSettings.largeShieldVanishStyle
                != ShieldVanishStyle.None)
            {
                DrawVanishSlider(listing, false);
            }

            // Spelled out because the group name alone invites the wrong reading:
            // "vanish" is the shield running out of charge or time, not the shield
            // being destroyed, and the two have separate settings.
            SettingsLayout.Note(
                listing,
                "VisualTweaks_ShieldDome_VanishNote".Translate());

            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_RestoreGroup".Translate());
            DrawRestoreChoice(listing, false);
            if (VisualTweaksSettings.largeShieldRestoreStyle
                != ShieldRestoreStyle.None)
            {
                DrawRestoreSlider(listing, false);
                DrawRestoreFirstSight(listing);
            }
        }

        /// <summary>
        /// Personal shields: vanilla belts, VEF's bubble comp, VEF's hediff shields and
        /// VEF's shield field when it is worn as apparel. They choose their own surface,
        /// opacity, break and hit feedback; every appearance and timing slider below
        /// edits only the personal family, never the projector dome.
        /// </summary>
        private static void DrawPersonalSection(Listing_Standard listing)
        {
            SettingsLayout.Header(
                listing,
                "VisualTweaks_ShieldDome_PersonalGroup".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldPersonal_VanillaOnly".Translate(),
                ref VisualTweaksSettings.personalShieldsVanillaOnly);
            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_LookGroup".Translate());

            listing.Label("VisualTweaks_ShieldDome_PersonalStyle".Translate());
            int styleIndex = IndexOf(
                PersonalShieldStyleOrder,
                VisualTweaksSettings.personalShieldDomeStyle);
            int pickedStyle = SettingsLayout.RadioRows(
                listing,
                ShieldStyleLabels(false),
                styleIndex,
                ShieldStyleTips(false),
                3);
            if (pickedStyle != styleIndex)
            {
                VisualTweaksSettings.personalShieldDomeStyle =
                    PersonalShieldStyleOrder[pickedStyle];
                BakeHexIfNewlyDrawn();
            }

            if (VisualTweaksSettings.personalShieldDomeStyle == ShieldDomeStyle.Hex)
            {
                DrawHexPanelSliders(listing, true);
                DrawHexDensity(listing, true);
            }
            else if (VisualTweaksSettings.personalShieldDomeStyle
                == ShieldDomeStyle.HexBubble)
            {
                DrawHexBubbleSettings(listing, true);
            }
            else if (VisualTweaksSettings.personalShieldDomeStyle
                == ShieldDomeStyle.Crisp)
            {
                DrawRidgeSliders(listing, true);
            }

            if (VisualTweaksSettings.personalShieldDomeStyle == ShieldDomeStyle.Hex
                || VisualTweaksSettings.personalShieldDomeStyle
                    == ShieldDomeStyle.HexBubble)
            {
                DrawHexCenterAperture(listing, true);
            }

            // With the pulse off, HexBubble replaces the belt's opacity with one
            // fixed value, so this slider would be a control that does nothing.
            if (VisualTweaksSettings.personalShieldDomeStyle
                    != ShieldDomeStyle.HexBubble
                || VisualTweaksSettings.hexBubblePulse)
            {
                VisualTweaksSettings.personalShieldOpacity = SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_PersonalOpacity".Translate(),
                    VisualTweaksSettings.personalShieldOpacity,
                    VisualTweaksSettings.MinPersonalShieldOpacity,
                    VisualTweaksSettings.MaxPersonalShieldOpacity,
                    "VisualTweaks_ShieldDome_PersonalOpacityTip".Translate());
            }

            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_BreakGroup".Translate());
            DrawBreakChoice(listing, true);

            if (VisualTweaksSettings.CurrentShieldBreakStyleFor(ShieldHexTarget.Personal)
                != ShieldBreakStyle.Vanilla)
            {
                DrawDissolveSliders(listing, true);
                DrawHexBreakJitter(listing, true);
            }

            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_VanishGroup".Translate());
            DrawVanishChoice(listing, true);
            if (VisualTweaksSettings.personalShieldVanishStyle
                != ShieldVanishStyle.None)
            {
                DrawVanishSlider(listing, true);
            }

            SettingsLayout.Note(
                listing,
                "VisualTweaks_ShieldDome_VanishNote".Translate());

            // The belt's own display rule: the bubble is only drawn for a drafted,
            // hostile or recently-in-combat wearer, so leaving that set hides the
            // surface without changing the shield. Off, the fade only follows the
            // shield state.
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldDome_PersonalVanishDisplay".Translate(),
                ref VisualTweaksSettings.personalShieldVanishFollowDisplay,
                "VisualTweaks_ShieldDome_PersonalVanishDisplayTip".Translate());

            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_RestoreGroup".Translate());
            DrawRestoreChoice(listing, true);
            if (VisualTweaksSettings.personalShieldRestoreStyle
                != ShieldRestoreStyle.None)
            {
                DrawRestoreSlider(listing, true);
                DrawRestoreFirstSight(listing);
            }

            // The same rule in the other direction. On, a bubble that reappears after
            // an undraft or a wake-up animates instead of popping, and a shield that
            // came back while hidden gets its animation when it becomes visible rather
            // than having it run out unseen.
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldDome_PersonalRestoreDisplay".Translate(),
                ref VisualTweaksSettings.personalShieldRestoreFollowDisplay,
                "VisualTweaks_ShieldDome_PersonalRestoreDisplayTip".Translate());

            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_PersonalHitGroup".Translate());
            int hitIndex = IndexOf(
                PersonalHitOrder,
                VisualTweaksSettings.personalShieldHitStyle);
            int pickedHit = SettingsLayout.RadioRow(
                listing,
                PersonalHitLabels(),
                hitIndex,
                PersonalHitTips());
            if (pickedHit != hitIndex)
            {
                VisualTweaksSettings.personalShieldHitStyle =
                    PersonalHitOrder[pickedHit];

                // Hex spread samples the belt's lattice even when the surface is
                // not hexagonal, so this is one of the moments the atlas may need
                // building. Apply is a no-op when it is already baked.
                BakeHexIfNewlyDrawn();
            }

            // Independent of which effect is selected: vanilla spawns this dust in
            // AbsorbedDamage whichever hit reaction is drawn. On by default, because
            // the puffs are sized for a pawn and bury a belt's small reaction.
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldDome_PersonalDisableHitDust".Translate(),
                ref VisualTweaksSettings.personalShieldDisableHitDust,
                "VisualTweaks_ShieldDome_PersonalDisableHitDustTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldDome_PersonalDisableHitFlash".Translate(),
                ref VisualTweaksSettings.personalShieldDisableHitFlash,
                "VisualTweaks_ShieldDome_PersonalDisableHitFlashTip".Translate());

            PersonalShieldHitStyle hitStyle =
                VisualTweaksSettings.personalShieldHitStyle;
            if (hitStyle == PersonalShieldHitStyle.Jitter)
            {
                VisualTweaksSettings.personalShieldJitterDistance =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_PersonalJitterDistance".Translate(),
                        VisualTweaksSettings.personalShieldJitterDistance,
                        VisualTweaksSettings.MinPersonalShieldJitterDistance,
                        VisualTweaksSettings.MaxPersonalShieldJitterDistance,
                        "VisualTweaks_ShieldDome_PersonalJitterDistanceTip".Translate(),
                        step: 0.01f);
            }
            else if (hitStyle == PersonalShieldHitStyle.Brighten)
            {
                VisualTweaksSettings.personalShieldBrightenStrength =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_PersonalBrighten".Translate(),
                        VisualTweaksSettings.personalShieldBrightenStrength,
                        VisualTweaksSettings.MinPersonalShieldBrightenStrength,
                        VisualTweaksSettings.MaxPersonalShieldBrightenStrength,
                        "VisualTweaks_ShieldDome_PersonalBrightenTip".Translate());
                VisualTweaksSettings.personalShieldBrightenAngle =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_PersonalBrightenAngle".Translate(),
                        VisualTweaksSettings.personalShieldBrightenAngle,
                        VisualTweaksSettings.MinPersonalShieldBrightenAngle,
                        VisualTweaksSettings.MaxPersonalShieldBrightenAngle,
                        "VisualTweaks_ShieldDome_PersonalBrightenAngleTip".Translate(),
                        step: 1f);
            }
            else if (hitStyle == PersonalShieldHitStyle.HexWave)
            {
                VisualTweaksSettings.personalShieldHexImpactStrength =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_PersonalHexImpact".Translate(),
                        VisualTweaksSettings.personalShieldHexImpactStrength,
                        VisualTweaksSettings.MinPersonalShieldHexImpactStrength,
                        VisualTweaksSettings.MaxPersonalShieldHexImpactStrength,
                        "VisualTweaks_ShieldDome_PersonalHexImpactTip".Translate());
                VisualTweaksSettings.personalShieldHexImpactShare =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_PersonalHexImpactReach".Translate(),
                        VisualTweaksSettings.personalShieldHexImpactShare,
                        VisualTweaksSettings.MinPersonalShieldHexImpactShare,
                        VisualTweaksSettings.MaxPersonalShieldHexImpactShare,
                        "VisualTweaks_ShieldDome_PersonalHexImpactReachTip".Translate());
            }

            // Jitter and Brighten share the surface pulse; HexWave already is a
            // pulse of its own and keeps its lattice sliders instead.
            if (hitStyle == PersonalShieldHitStyle.Jitter
                || hitStyle == PersonalShieldHitStyle.Brighten)
            {
                VisualTweaksSettings.personalShieldPulseStrength =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_PersonalPulseStrength".Translate(),
                        VisualTweaksSettings.personalShieldPulseStrength,
                        VisualTweaksSettings.MinPersonalShieldPulseStrength,
                        VisualTweaksSettings.MaxPersonalShieldPulseStrength,
                        "VisualTweaks_ShieldDome_PersonalPulseStrengthTip".Translate());
            }

            VisualTweaksSettings.personalShieldJitterTicks =
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_PersonalHitDuration".Translate(),
                    VisualTweaksSettings.personalShieldJitterTicks,
                    VisualTweaksSettings.MinPersonalShieldJitterTicks,
                    VisualTweaksSettings.MaxPersonalShieldJitterTicks,
                    "VisualTweaks_ShieldDome_PersonalHitDurationTip".Translate(),
                    step: 1f);
        }

        /// <summary>Ridge width and brightness for one shield family.</summary>
        private static void DrawRidgeSliders(Listing_Standard listing, bool personal)
        {
            if (personal)
            {
                VisualTweaksSettings.personalShieldRidgeWidth = SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_RidgeWidth".Translate(),
                    VisualTweaksSettings.personalShieldRidgeWidth,
                    VisualTweaksSettings.MinShieldRidgeWidth,
                    VisualTweaksSettings.MaxShieldRidgeWidth,
                    "VisualTweaks_ShieldDome_RidgeWidthTip".Translate());
                VisualTweaksSettings.personalShieldRidgeBrightness =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_RidgeBrightness".Translate(),
                        VisualTweaksSettings.personalShieldRidgeBrightness,
                        0f,
                        1f,
                        "VisualTweaks_ShieldDome_RidgeBrightnessTip".Translate());
                return;
            }

            VisualTweaksSettings.largeShieldRidgeWidth = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_RidgeWidth".Translate(),
                VisualTweaksSettings.largeShieldRidgeWidth,
                VisualTweaksSettings.MinShieldRidgeWidth,
                VisualTweaksSettings.MaxShieldRidgeWidth,
                "VisualTweaks_ShieldDome_RidgeWidthTip".Translate());
            VisualTweaksSettings.largeShieldRidgeBrightness = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_RidgeBrightness".Translate(),
                VisualTweaksSettings.largeShieldRidgeBrightness,
                0f,
                1f,
                "VisualTweaks_ShieldDome_RidgeBrightnessTip".Translate());
        }

        /// <summary>
        /// The hex bubble's own controls. It reuses the lattice settings that
        /// actually apply to a transparent net — line brightness, density and the
        /// bake button — but not the panel-brightness slider: there are no panels.
        /// Both shield families edit the same scan values; a scan is a look, not
        /// per-shield state.
        /// </summary>
        private static void DrawHexBubbleSettings(
            Listing_Standard listing,
            bool personal)
        {
            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_HexBubbleGroup".Translate());

            VisualTweaksSettings.hexBubbleScanPeriod = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_HexBubbleScanPeriod".Translate(),
                VisualTweaksSettings.hexBubbleScanPeriod,
                VisualTweaksSettings.MinHexBubbleScanPeriod,
                VisualTweaksSettings.MaxHexBubbleScanPeriod,
                "VisualTweaks_ShieldDome_HexBubbleScanPeriodTip".Translate(),
                step: 0.1f);

            listing.Label(
                "VisualTweaks_ShieldDome_HexBubbleScanDirection".Translate());
            int direction = SettingsLayout.RadioRow(
                listing,
                new string[]
                {
                    "VisualTweaks_ShieldDome_HexBubbleDirDown".Translate(),
                    "VisualTweaks_ShieldDome_HexBubbleDirUp".Translate()
                },
                VisualTweaksSettings.hexBubbleScanDown ? 0 : 1);
            VisualTweaksSettings.hexBubbleScanDown = direction == 0;

            listing.CheckboxLabeled(
                "VisualTweaks_ShieldDome_HexBubbleStagger".Translate(),
                ref VisualTweaksSettings.hexBubblePerShieldScanPhase,
                "VisualTweaks_ShieldDome_HexBubbleStaggerTip".Translate());

            VisualTweaksSettings.hexBubbleFeather = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_HexBubbleFeather".Translate(),
                VisualTweaksSettings.hexBubbleFeather,
                VisualTweaksSettings.MinHexBubbleFeather,
                VisualTweaksSettings.MaxHexBubbleFeather,
                "VisualTweaks_ShieldDome_HexBubbleFeatherTip".Translate());

            VisualTweaksSettings.hexBubbleStripes = Mathf.RoundToInt(
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_HexBubbleStripes".Translate(),
                    VisualTweaksSettings.hexBubbleStripes,
                    VisualTweaksSettings.MinHexBubbleStripes,
                    VisualTweaksSettings.MaxHexBubbleStripes,
                    "VisualTweaks_ShieldDome_HexBubbleStripesTip".Translate(),
                    step: 1f));

            VisualTweaksSettings.hexBubbleBaseline = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_HexBubbleBaseline".Translate(),
                VisualTweaksSettings.hexBubbleBaseline,
                VisualTweaksSettings.MinHexBubbleBaseline,
                VisualTweaksSettings.MaxHexBubbleBaseline,
                "VisualTweaks_ShieldDome_HexBubbleBaselineTip".Translate());

            listing.CheckboxLabeled(
                "VisualTweaks_ShieldDome_HexBubblePulse".Translate(),
                ref VisualTweaksSettings.hexBubblePulse,
                "VisualTweaks_ShieldDome_HexBubblePulseTip".Translate());

            SettingsLayout.Note(
                listing,
                "VisualTweaks_ShieldDome_HexBubbleNote".Translate());

            DrawHexLineSlider(listing, personal);
            DrawHexDensity(listing, personal);
        }

        /// <summary>Panel and line brightness for the panel-shell surface.</summary>
        private static void DrawHexPanelSliders(
            Listing_Standard listing,
            bool personal)
        {
            if (personal)
            {
                VisualTweaksSettings.personalShieldHexFaceStrength =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_HexFace".Translate(),
                        VisualTweaksSettings.personalShieldHexFaceStrength,
                        VisualTweaksSettings.MinShieldHexFace,
                        VisualTweaksSettings.MaxShieldHexFace,
                        "VisualTweaks_ShieldDome_HexFaceTip".Translate());
            }
            else
            {
                VisualTweaksSettings.largeShieldHexFaceStrength =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_HexFace".Translate(),
                        VisualTweaksSettings.largeShieldHexFaceStrength,
                        VisualTweaksSettings.MinShieldHexFace,
                        VisualTweaksSettings.MaxShieldHexFace,
                        "VisualTweaks_ShieldDome_HexFaceTip".Translate());
            }

            DrawHexLineSlider(listing, personal);
        }

        /// <summary>
        /// Line brightness only. One saved value and one slider for both the
        /// panel shell and the hex bubble's transparent net.
        /// </summary>
        private static void DrawHexLineSlider(
            Listing_Standard listing,
            bool personal)
        {
            if (personal)
            {
                VisualTweaksSettings.personalShieldHexLineStrength =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_HexLine".Translate(),
                        VisualTweaksSettings.personalShieldHexLineStrength,
                        VisualTweaksSettings.MinShieldHexLine,
                        VisualTweaksSettings.MaxShieldHexLine,
                        "VisualTweaks_ShieldDome_HexLineTip".Translate());
                return;
            }

            VisualTweaksSettings.largeShieldHexLineStrength =
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_HexLine".Translate(),
                    VisualTweaksSettings.largeShieldHexLineStrength,
                    VisualTweaksSettings.MinShieldHexLine,
                    VisualTweaksSettings.MaxShieldHexLine,
                    "VisualTweaks_ShieldDome_HexLineTip".Translate());
        }

        /// <summary>
        /// The centre aperture shared by the panel shell and the hex bubble. A
        /// shield is most in the way where a real glass dome is clearest — dead
        /// centre, facing the viewer — so the static surface fades to zero at the
        /// centre and climbs back to full over this radius, while the rim, the
        /// scan band and every hit/break effect stay untouched. Per family: a
        /// 1.2-cell belt is centred on the pawn it protects and needs a different
        /// amount of clearance than a 25-cell projector dome.
        /// </summary>
        private static void DrawHexCenterAperture(
            Listing_Standard listing,
            bool personal)
        {
            SettingsLayout.SubHeader(
                listing,
                "VisualTweaks_ShieldDome_HexCenterGroup".Translate());

            if (personal)
            {
                VisualTweaksSettings.personalShieldCenterClear =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_HexCenterClear".Translate(),
                        VisualTweaksSettings.personalShieldCenterClear,
                        VisualTweaksSettings.MinShieldCenterClear,
                        VisualTweaksSettings.MaxShieldCenterClear,
                        "VisualTweaks_ShieldDome_HexCenterClearTip".Translate());
                return;
            }

            VisualTweaksSettings.largeShieldCenterClear =
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_HexCenterClear".Translate(),
                    VisualTweaksSettings.largeShieldCenterClear,
                    VisualTweaksSettings.MinShieldCenterClear,
                    VisualTweaksSettings.MaxShieldCenterClear,
                    "VisualTweaks_ShieldDome_HexCenterClearTip".Translate());
        }

        /// <summary>
        /// The density slider edits a draft; only the button rebakes, because a
        /// rebuild is hundreds of milliseconds of main-thread work. Each family
        /// has its own lattice and its own applied value.
        /// </summary>
        private static void DrawHexDensity(Listing_Standard listing, bool personal)
        {
            if (personal)
            {
                VisualTweaksSettings.personalShieldHexDensity =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_PersonalHexDensity".Translate(),
                        VisualTweaksSettings.personalShieldHexDensity,
                        VisualTweaksSettings.MinShieldHexDensity,
                        VisualTweaksSettings.MaxShieldHexDensity,
                        "VisualTweaks_ShieldDome_PersonalHexDensityTip".Translate(),
                        step: 1f);

                int draft = Mathf.RoundToInt(
                    VisualTweaksSettings.personalShieldHexDensity);
                int baked = VisualTweaksSettings.personalShieldHexDensityApplied;

                if (SettingsLayout.ButtonRow(
                        listing,
                        new[]
                        {
                            "VisualTweaks_ShieldDome_PersonalHexBake".Translate()
                                .ToString()
                        }) == 0)
                {
                    ShieldHexMap.Apply(ShieldHexTarget.Personal, draft);
                    baked = VisualTweaksSettings.personalShieldHexDensityApplied;
                }

                if (draft != baked)
                {
                    SettingsLayout.Note(
                        listing,
                        "VisualTweaks_ShieldDome_PersonalHexPending".Translate(
                            baked,
                            draft));
                }

                return;
            }

            VisualTweaksSettings.shieldHexDensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_HexDensity".Translate(),
                VisualTweaksSettings.shieldHexDensity,
                VisualTweaksSettings.MinShieldHexDensity,
                VisualTweaksSettings.MaxShieldHexDensity,
                "VisualTweaks_ShieldDome_HexDensityTip".Translate(),
                step: 1f);

            int domeDraft = Mathf.RoundToInt(VisualTweaksSettings.shieldHexDensity);
            int domeBaked = VisualTweaksSettings.shieldHexDensityApplied;

            if (SettingsLayout.ButtonRow(
                    listing,
                    new[] { "VisualTweaks_ShieldDome_HexBake".Translate().ToString() }) == 0)
            {
                ShieldHexMap.Apply(ShieldHexTarget.Large, domeDraft);
                domeBaked = VisualTweaksSettings.shieldHexDensityApplied;
            }

            if (domeDraft != domeBaked)
            {
                SettingsLayout.Note(
                    listing,
                    "VisualTweaks_ShieldDome_HexPending".Translate(
                        domeBaked,
                        domeDraft));
            }
        }

        /// <summary>The dome's hit reaction, with the settings of the chosen style.</summary>
        private static void DrawDomeImpactChoice(Listing_Standard listing)
        {
            // HexBubble offers the panel shell's hit set, including the lattice
            // wave, and reads/writes the same saved field and default.
            bool hexSurface =
                VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Hex
                || VisualTweaksSettings.shieldDomeStyle
                    == ShieldDomeStyle.HexBubble;
            ShieldImpactStyle[] order = hexSurface
                ? HexImpactOrder
                : StandardImpactOrder;
            ShieldImpactStyle current = hexSurface
                ? VisualTweaksSettings.hexShieldImpactStyle
                : (VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Vanilla
                    || VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Bubble)
                    ? VisualTweaksSettings.vanillaShieldImpactStyle
                    : VisualTweaksSettings.crispShieldImpactStyle;

            int index = IndexOf(order, current);
            int picked = SettingsLayout.RadioRow(
                listing,
                ImpactLabels(hexSurface),
                index,
                ImpactTips(hexSurface));
            if (picked != index)
            {
                ShieldImpactStyle value = order[picked];
                if (hexSurface)
                {
                    VisualTweaksSettings.hexShieldImpactStyle = value;
                }
                else if (VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Vanilla
                    || VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Bubble)
                {
                    VisualTweaksSettings.vanillaShieldImpactStyle = value;
                }
                else
                {
                    VisualTweaksSettings.crispShieldImpactStyle = value;
                }
            }

            if (VisualTweaksSettings.CurrentShieldImpactStyle
                == ShieldImpactStyle.HexWave)
            {
                VisualTweaksSettings.shieldHexImpactStrength = SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_HexImpact".Translate(),
                    VisualTweaksSettings.shieldHexImpactStrength,
                    VisualTweaksSettings.MinShieldHexImpactStrength,
                    VisualTweaksSettings.MaxShieldHexImpactStrength,
                    "VisualTweaks_ShieldDome_HexImpactTip".Translate());
                VisualTweaksSettings.shieldHexImpactShare = SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_HexImpactReach".Translate(),
                    VisualTweaksSettings.shieldHexImpactShare,
                    VisualTweaksSettings.MinShieldHexImpactShare,
                    VisualTweaksSettings.MaxShieldHexImpactShare,
                    "VisualTweaks_ShieldDome_HexImpactReachTip".Translate());
                return;
            }

            VisualTweaksSettings.shieldFlareAlpha = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_FlareAlpha".Translate(),
                VisualTweaksSettings.shieldFlareAlpha,
                VisualTweaksSettings.MinShieldFlareAlpha,
                VisualTweaksSettings.MaxShieldFlareAlpha,
                "VisualTweaks_ShieldDome_FlareAlphaTip".Translate());
            VisualTweaksSettings.shieldFlareDamageInfluence = SettingsLayout.Slider(
                listing,
                "VisualTweaks_ShieldDome_FlareDamage".Translate(),
                VisualTweaksSettings.shieldFlareDamageInfluence,
                0f,
                1f,
                "VisualTweaks_ShieldDome_FlareDamageTip".Translate());

            if (VisualTweaksSettings.CurrentShieldImpactStyle
                == ShieldImpactStyle.Flare)
            {
                VisualTweaksSettings.shieldFlareSizeScale = SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_FlareSize".Translate(),
                    VisualTweaksSettings.shieldFlareSizeScale,
                    VisualTweaksSettings.MinShieldFlareSize,
                    VisualTweaksSettings.MaxShieldFlareSize,
                    "VisualTweaks_ShieldDome_FlareSizeTip".Translate());
            }
            else
            {
                VisualTweaksSettings.shieldBrightenAngle = SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_BrightenAngle".Translate(),
                    VisualTweaksSettings.shieldBrightenAngle,
                    VisualTweaksSettings.MinShieldBrightenAngle,
                    VisualTweaksSettings.MaxShieldBrightenAngle,
                    "VisualTweaks_ShieldDome_BrightenAngleTip".Translate(),
                    step: 1f);
            }
        }

        /// <summary>
        /// Restore choice for one family. Family-wide, not per surface: a shield coming
        /// back online is the same event whichever surface is selected.
        /// </summary>
        private static void DrawRestoreChoice(Listing_Standard listing, bool personal)
        {
            ShieldRestoreStyle current = personal
                ? VisualTweaksSettings.personalShieldRestoreStyle
                : VisualTweaksSettings.largeShieldRestoreStyle;

            int index = IndexOf(RestoreOrder, current);
            int picked = SettingsLayout.RadioRow(
                listing,
                RestoreLabels(),
                index,
                RestoreTips());
            if (picked == index)
            {
                return;
            }

            if (personal)
            {
                VisualTweaksSettings.personalShieldRestoreStyle = RestoreOrder[picked];
            }
            else
            {
                VisualTweaksSettings.largeShieldRestoreStyle = RestoreOrder[picked];
            }
        }

        /// <summary>Timing for one family's restore animation.</summary>
        private static void DrawRestoreSlider(Listing_Standard listing, bool personal)
        {
            if (personal)
            {
                VisualTweaksSettings.personalShieldRestoreTicks =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_RestoreTime".Translate(),
                        VisualTweaksSettings.personalShieldRestoreTicks,
                        VisualTweaksSettings.MinShieldRestoreTicks,
                        VisualTweaksSettings.MaxShieldRestoreTicks,
                        "VisualTweaks_ShieldDome_RestoreTimeTip".Translate(),
                        step: 1f);
                return;
            }

            VisualTweaksSettings.largeShieldRestoreTicks =
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_RestoreTime".Translate(),
                    VisualTweaksSettings.largeShieldRestoreTicks,
                    VisualTweaksSettings.MinShieldRestoreTicks,
                    VisualTweaksSettings.MaxShieldRestoreTicks,
                    "VisualTweaks_ShieldDome_RestoreTimeTip".Translate(),
                    step: 1f);
        }

        /// <summary>
        /// Whether a shield that has never been drawn before animates in.
        ///
        /// One switch for both families, so it is drawn in whichever restore group is
        /// on screen and edits the same field either way — a user reading the personal
        /// section should not have to hunt for it in the dome section, and the two
        /// checkboxes can never disagree.
        /// </summary>
        private static void DrawRestoreFirstSight(Listing_Standard listing)
        {
            listing.CheckboxLabeled(
                "VisualTweaks_ShieldDome_RestoreFirstSight".Translate(),
                ref VisualTweaksSettings.shieldRestoreOnFirstSight,
                "VisualTweaks_ShieldDome_RestoreFirstSightTip".Translate());
        }

        /// <summary>
        /// How one family leaves the screen when it was not broken. One value per
        /// family, like the restore choice: the same event on every surface.
        /// </summary>
        private static void DrawVanishChoice(Listing_Standard listing, bool personal)
        {
            ShieldVanishStyle current = personal
                ? VisualTweaksSettings.personalShieldVanishStyle
                : VisualTweaksSettings.largeShieldVanishStyle;

            int index = IndexOf(VanishOrder, current);
            int picked = SettingsLayout.RadioRow(
                listing,
                VanishLabels(),
                index,
                VanishTips());
            if (picked == index)
            {
                return;
            }

            if (personal)
            {
                VisualTweaksSettings.personalShieldVanishStyle = VanishOrder[picked];
            }
            else
            {
                VisualTweaksSettings.largeShieldVanishStyle = VanishOrder[picked];
            }
        }

        /// <summary>Timing for one family's vanish animation.</summary>
        private static void DrawVanishSlider(Listing_Standard listing, bool personal)
        {
            if (personal)
            {
                VisualTweaksSettings.personalShieldVanishTicks =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_VanishTime".Translate(),
                        VisualTweaksSettings.personalShieldVanishTicks,
                        VisualTweaksSettings.MinShieldVanishTicks,
                        VisualTweaksSettings.MaxShieldVanishTicks,
                        "VisualTweaks_ShieldDome_VanishTimeTip".Translate(),
                        step: 1f);
                return;
            }

            VisualTweaksSettings.largeShieldVanishTicks =
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_VanishTime".Translate(),
                    VisualTweaksSettings.largeShieldVanishTicks,
                    VisualTweaksSettings.MinShieldVanishTicks,
                    VisualTweaksSettings.MaxShieldVanishTicks,
                    "VisualTweaks_ShieldDome_VanishTimeTip".Translate(),
                    step: 1f);
        }

        /// <summary>
        /// Break choice for one family. Each family stores its choice per surface, so
        /// the dome and the belt never move each other and switching a surface back
        /// and forth keeps that surface's choice.
        /// </summary>
        private static void DrawBreakChoice(Listing_Standard listing, bool personal)
        {
            // The hex bubble shares the panel-loss break and its default: the
            // lattice is the same, so losing whole panels reads the same way.
            bool hexSurface = personal
                ? VisualTweaksSettings.personalShieldDomeStyle == ShieldDomeStyle.Hex
                    || VisualTweaksSettings.personalShieldDomeStyle
                        == ShieldDomeStyle.HexBubble
                : VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Hex
                    || VisualTweaksSettings.shieldDomeStyle
                        == ShieldDomeStyle.HexBubble;
            ShieldBreakStyle[] order = hexSurface
                ? HexBreakOrder
                : StandardBreakOrder;
            ShieldBreakStyle current = personal
                ? VisualTweaksSettings.CurrentShieldBreakStyleFor(ShieldHexTarget.Personal)
                : VisualTweaksSettings.CurrentShieldBreakStyle;

            int index = IndexOf(order, current);
            int picked = SettingsLayout.RadioRow(
                listing,
                BreakLabels(hexSurface),
                index,
                BreakTips(hexSurface));
            if (picked == index)
            {
                return;
            }

            ShieldBreakStyle value = order[picked];
            if (personal)
            {
                if (hexSurface)
                {
                    VisualTweaksSettings.personalHexShieldBreakStyle = value;
                }
                else if (VisualTweaksSettings.personalShieldDomeStyle
                    == ShieldDomeStyle.Vanilla)
                {
                    VisualTweaksSettings.personalVanillaShieldBreakStyle = value;
                }
                else
                {
                    VisualTweaksSettings.personalCrispShieldBreakStyle = value;
                }

                return;
            }

            if (hexSurface)
            {
                VisualTweaksSettings.largeHexShieldBreakStyle = value;
            }
            else if (VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Vanilla
                || VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Bubble)
            {
                VisualTweaksSettings.largeVanillaShieldBreakStyle = value;
            }
            else
            {
                VisualTweaksSettings.largeCrispShieldBreakStyle = value;
            }
        }

        /// <summary>
        /// How far each lost panel's own moment drifts from the ring sweeping over
        /// it.
        ///
        /// One value for both families, like the restore-on-first-appearance switch:
        /// it is drawn in whichever break group is on screen and edits the same
        /// field either way. Hidden unless the current surface really breaks into
        /// panels — on every other break style the uniform is never read, and a
        /// control that changes nothing is worse than no control.
        /// </summary>
        private static void DrawHexBreakJitter(Listing_Standard listing, bool personal)
        {
            ShieldBreakStyle style = personal
                ? VisualTweaksSettings.CurrentShieldBreakStyleFor(
                    ShieldHexTarget.Personal)
                : VisualTweaksSettings.CurrentShieldBreakStyle;
            if (style != ShieldBreakStyle.HexDissipate)
            {
                return;
            }

            VisualTweaksSettings.shieldHexBreakJitter =
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_HexBreakJitter".Translate(),
                    VisualTweaksSettings.shieldHexBreakJitter,
                    VisualTweaksSettings.MinHexBreakJitter,
                    VisualTweaksSettings.MaxHexBreakJitter,
                    "VisualTweaks_ShieldDome_HexBreakJitterTip".Translate());
        }

        /// <summary>Timing and brightness for one family's custom break.</summary>
        private static void DrawDissolveSliders(Listing_Standard listing, bool personal)
        {
            if (personal)
            {
                VisualTweaksSettings.personalShieldDissolveTicks =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_DissolveTime".Translate(),
                        VisualTweaksSettings.personalShieldDissolveTicks,
                        VisualTweaksSettings.MinShieldDissolveTicks,
                        VisualTweaksSettings.MaxShieldDissolveTicks,
                        "VisualTweaks_ShieldDome_DissolveTimeTip".Translate(),
                        step: 1f);
                VisualTweaksSettings.personalShieldDissolveBrightness =
                    SettingsLayout.Slider(
                        listing,
                        "VisualTweaks_ShieldDome_DissolveBrightness".Translate(),
                        VisualTweaksSettings.personalShieldDissolveBrightness,
                        VisualTweaksSettings.MinShieldDissolveBrightness,
                        VisualTweaksSettings.MaxShieldDissolveBrightness,
                        "VisualTweaks_ShieldDome_DissolveBrightnessTip".Translate());
                return;
            }

            VisualTweaksSettings.largeShieldDissolveTicks =
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_DissolveTime".Translate(),
                    VisualTweaksSettings.largeShieldDissolveTicks,
                    VisualTweaksSettings.MinShieldDissolveTicks,
                    VisualTweaksSettings.MaxShieldDissolveTicks,
                    "VisualTweaks_ShieldDome_DissolveTimeTip".Translate(),
                    step: 1f);
            VisualTweaksSettings.largeShieldDissolveBrightness =
                SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_ShieldDome_DissolveBrightness".Translate(),
                    VisualTweaksSettings.largeShieldDissolveBrightness,
                    VisualTweaksSettings.MinShieldDissolveBrightness,
                    VisualTweaksSettings.MaxShieldDissolveBrightness,
                    "VisualTweaks_ShieldDome_DissolveBrightnessTip".Translate());
        }

        /// <summary>
        /// Heat and cold share one tab. They are two ends of the same dial, and each
        /// section is short enough that two tabs cost a slot in the tab strip for very
        /// little content. The section headers keep the two effects apart.
        /// </summary>
        private static void DoTemperatureTab(Listing_Standard listing)
        {
            DoHeatSection(listing);
            DoColdSection(listing);

            SettingsLayout.Finish(listing);
        }

        private static void DoHeatSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Temp_GroupHeat".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Heat_Enable".Translate(),
                ref VisualTweaksSettings.heatHazeEnabled,
                "VisualTweaks_Heat_EnableTip".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Heat_HighFrequency".Translate(),
                ref VisualTweaksSettings.heatHazeHighFrequency,
                "VisualTweaks_Heat_HighFrequencyTip".Translate());

            // Per-cell sampling needs AO: vanilla resolves temperature per room, so a
            // cell-by-cell read would hand back the same value across the room at a much
            // higher cost. The row is hidden rather than disabled, matching the wind tab —
            // as a companion mod there is nothing the user could do about a missing AO, so
            // a greyed control plus an explanation is just noise.
            if (AOIntegration.PerCellTemperatureAvailable)
            {
                listing.CheckboxLabeled(
                    "VisualTweaks_Heat_PerCellTemp".Translate(),
                    ref VisualTweaksSettings.heatHazePerCellTemp,
                    "VisualTweaks_Heat_PerCellTempTip".Translate());
            }

            if (!HeatHazeBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Heat_ShaderMissing".Translate());
            }

            SettingsLayout.SubHeader(listing, "VisualTweaks_Temp_GroupLook".Translate());
            VisualTweaksSettings.heatHazeStartTemp = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Heat_StartTemp".Translate(),
                VisualTweaksSettings.heatHazeStartTemp,
                VisualTweaksSettings.MinHeatStartTemp,
                VisualTweaksSettings.MaxHeatStartTemp,
                "VisualTweaks_Heat_StartTempTip".Translate(),
                step: 1f);
            VisualTweaksSettings.heatHazeFullTemp = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Heat_FullTemp".Translate(),
                VisualTweaksSettings.heatHazeFullTemp,
                VisualTweaksSettings.MinHeatFullTemp,
                VisualTweaksSettings.MaxHeatFullTemp,
                "VisualTweaks_Heat_FullTempTip".Translate(),
                step: 1f);
            if (VisualTweaksSettings.heatHazeFullTemp < VisualTweaksSettings.heatHazeStartTemp + 1f)
            {
                VisualTweaksSettings.heatHazeFullTemp = Mathf.Min(
                    VisualTweaksSettings.MaxHeatFullTemp,
                    VisualTweaksSettings.heatHazeStartTemp + 1f);
            }
            VisualTweaksSettings.heatHazeIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Heat_Intensity".Translate(),
                VisualTweaksSettings.heatHazeIntensity,
                VisualTweaksSettings.MinHeatIntensity,
                VisualTweaksSettings.MaxHeatIntensity,
                "VisualTweaks_Heat_IntensityTip".Translate());
            VisualTweaksSettings.heatHazeAmplitude = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Heat_Amplitude".Translate(),
                VisualTweaksSettings.heatHazeAmplitude,
                VisualTweaksSettings.MinHeatAmplitude,
                VisualTweaksSettings.MaxHeatAmplitude,
                "VisualTweaks_Heat_AmplitudeTip".Translate());
            VisualTweaksSettings.heatHazeScale = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Heat_Scale".Translate(),
                VisualTweaksSettings.heatHazeScale,
                VisualTweaksSettings.MinHeatScale,
                VisualTweaksSettings.MaxHeatScale,
                "VisualTweaks_Heat_ScaleTip".Translate());
            VisualTweaksSettings.heatHazeSpeed = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Heat_Speed".Translate(),
                VisualTweaksSettings.heatHazeSpeed,
                VisualTweaksSettings.MinHeatSpeed,
                VisualTweaksSettings.MaxHeatSpeed,
                "VisualTweaks_Heat_SpeedTip".Translate(),
                step: 0.1f);
            VisualTweaksSettings.heatHazeFireBoost = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Heat_FireBoost".Translate(),
                VisualTweaksSettings.heatHazeFireBoost,
                VisualTweaksSettings.MinHeatFireBoost,
                VisualTweaksSettings.MaxHeatFireBoost,
                "VisualTweaks_Heat_FireBoostTip".Translate());
        }

        private static void DoColdSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Temp_GroupCold".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Cold_Enable".Translate(),
                ref VisualTweaksSettings.coldMistEnabled,
                "VisualTweaks_Cold_EnableTip".Translate());

            if (!ColdMistBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Cold_ShaderMissing".Translate());
            }

            SettingsLayout.SubHeader(listing, "VisualTweaks_Temp_GroupLook".Translate());
            VisualTweaksSettings.coldMistStartTemp = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Cold_StartTemp".Translate(),
                VisualTweaksSettings.coldMistStartTemp,
                VisualTweaksSettings.MinColdStartTemp,
                VisualTweaksSettings.MaxColdStartTemp,
                "VisualTweaks_Cold_StartTempTip".Translate(),
                step: 1f);
            VisualTweaksSettings.coldMistFullTemp = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Cold_FullTemp".Translate(),
                VisualTweaksSettings.coldMistFullTemp,
                VisualTweaksSettings.MinColdFullTemp,
                VisualTweaksSettings.MaxColdFullTemp,
                "VisualTweaks_Cold_FullTempTip".Translate(),
                step: 1f);

            // The cold ramp interpolates from full up to start; an inverted or equal
            // pair would make the shader's smoothstep degenerate.
            if (VisualTweaksSettings.coldMistFullTemp
                > VisualTweaksSettings.coldMistStartTemp - 1f)
            {
                VisualTweaksSettings.coldMistFullTemp = Mathf.Max(
                    VisualTweaksSettings.MinColdFullTemp,
                    VisualTweaksSettings.coldMistStartTemp - 1f);
            }

            VisualTweaksSettings.coldMistOpacity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Cold_Opacity".Translate(),
                VisualTweaksSettings.coldMistOpacity,
                VisualTweaksSettings.MinColdOpacity,
                VisualTweaksSettings.MaxColdOpacity,
                "VisualTweaks_Cold_OpacityTip".Translate());
            VisualTweaksSettings.coldMistCoverage = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Cold_Coverage".Translate(),
                VisualTweaksSettings.coldMistCoverage,
                VisualTweaksSettings.MinColdCoverage,
                VisualTweaksSettings.MaxColdCoverage,
                "VisualTweaks_Cold_CoverageTip".Translate());
            VisualTweaksSettings.coldMistScale = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Cold_Scale".Translate(),
                VisualTweaksSettings.coldMistScale,
                VisualTweaksSettings.MinColdScale,
                VisualTweaksSettings.MaxColdScale,
                "VisualTweaks_Cold_ScaleTip".Translate());
            VisualTweaksSettings.coldMistSpeed = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Cold_Speed".Translate(),
                VisualTweaksSettings.coldMistSpeed,
                VisualTweaksSettings.MinColdSpeed,
                VisualTweaksSettings.MaxColdSpeed,
                "VisualTweaks_Cold_SpeedTip".Translate(),
                step: 0.1f);
        }

        /// <summary>
        /// Also part of the gas tab now: vacuum leak is another way escaping air is
        /// drawn, driven by Odyssey's pressure difference instead of gas cell density.
        /// Keeping it last leaves the gas controls where they have always been.
        /// </summary>
        private static void DoLeakSection(Listing_Standard listing)
        {
            SettingsLayout.Header(listing, "VisualTweaks_Gas_GroupLeak".Translate());
            listing.CheckboxLabeled(
                "VisualTweaks_Leak_Enable".Translate(),
                ref VisualTweaksSettings.vacuumLeakEnabled,
                "VisualTweaks_Leak_EnableTip".Translate());

            if (!VacuumLeakBridge.ShaderReady)
            {
                SettingsLayout.Warning(listing, "VisualTweaks_Leak_ShaderMissing".Translate());
            }

            IsoRim3DDisabledNote(
                listing,
                "VisualTweaks_IsoRim3D_DisabledNote",
                "VisualTweaks_IsoRim3D_DisabledNoteActive");

            SettingsLayout.SubHeader(listing, "VisualTweaks_Leak_GroupLook".Translate());
            VisualTweaksSettings.vacuumLeakIntensity = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Leak_Intensity".Translate(),
                VisualTweaksSettings.vacuumLeakIntensity,
                VisualTweaksSettings.MinLeakIntensity,
                VisualTweaksSettings.MaxLeakIntensity,
                "VisualTweaks_Leak_IntensityTip".Translate());
            VisualTweaksSettings.vacuumLeakSpeed = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Leak_Speed".Translate(),
                VisualTweaksSettings.vacuumLeakSpeed,
                VisualTweaksSettings.MinLeakSpeed,
                VisualTweaksSettings.MaxLeakSpeed,
                "VisualTweaks_Leak_SpeedTip".Translate());
            VisualTweaksSettings.vacuumLeakDurationScale = SettingsLayout.Slider(
                listing,
                "VisualTweaks_Leak_DurationScale".Translate(),
                VisualTweaksSettings.vacuumLeakDurationScale,
                VisualTweaksSettings.MinLeakDurationScale,
                VisualTweaksSettings.MaxLeakDurationScale,
                "VisualTweaks_Leak_DurationScaleTip".Translate(),
                step: 0.05f);

            listing.CheckboxLabeled(
                "VisualTweaks_Leak_Distortion".Translate(),
                ref VisualTweaksSettings.vacuumLeakDistortion,
                "VisualTweaks_Leak_DistortionTip".Translate());

            if (VisualTweaksSettings.vacuumLeakDistortion)
            {
                VisualTweaksSettings.vacuumLeakDistortionStrength = SettingsLayout.Slider(
                    listing,
                    "VisualTweaks_Leak_DistortionStrength".Translate(),
                    VisualTweaksSettings.vacuumLeakDistortionStrength,
                    VisualTweaksSettings.MinLeakDistortion,
                    VisualTweaksSettings.MaxLeakDistortion,
                    "VisualTweaks_Leak_DistortionStrengthTip".Translate(),
                    step: 1f);
            }

            SettingsLayout.SubHeader(listing, "VisualTweaks_Leak_GroupDebug".Translate());
            SettingsLayout.DevModeCheckbox(
                listing,
                "VisualTweaks_Leak_Trace".Translate(),
                ref VisualTweaksSettings.vacuumLeakTrace,
                "VisualTweaks_Leak_TraceTip".Translate());
        }

        /// <summary>
        /// Bakes while the settings page is open, not on the next shield that happens to
        /// be drawn. A settings window is the one moment the player expects the pause,
        /// and it keeps a mid-game style switch from hitching during a fight. No-op
        /// unless the panel style is selected and drawable, and cheap when the texture
        /// is already baked.
        /// </summary>
        private static void BakeHexIfNewlyDrawn()
        {
            if (VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.Hex
                || VisualTweaksSettings.shieldDomeStyle == ShieldDomeStyle.HexBubble
                || VisualTweaksSettings.personalShieldDomeStyle == ShieldDomeStyle.Hex
                || VisualTweaksSettings.personalShieldDomeStyle
                    == ShieldDomeStyle.HexBubble
                || VisualTweaksSettings.personalShieldHitStyle
                    == PersonalShieldHitStyle.HexWave)
            {
                // Apply records the density for both families and bakes only the one
                // that would sample the lattice — its surface or, for a belt, its
                // Hex spread hit effect. Switching either later calls this again, so
                // the atlas is built at that moment.
                ShieldHexMap.Apply(
                    ShieldHexTarget.Large,
                    VisualTweaksSettings.shieldHexDensityApplied);
                ShieldHexMap.Apply(
                    ShieldHexTarget.Personal,
                    VisualTweaksSettings.personalShieldHexDensityApplied);
            }
        }
    }
}
