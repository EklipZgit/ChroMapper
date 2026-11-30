using System;
using System.Linq;
using Beatmap.Animations;
using SimpleJSON;
using UnityEngine;

public class BeatmapRuntimeContext : MonoBehaviour
{
    public AudioTimeSyncController Atsc;
    public AudioLink.AudioLink AudioLink;
    public EnvironmentListSO EnvironmentList;
    [SerializeField] private MirrorRendererSO mirrorRenderer;
    [SerializeField] private CameraManager cameraManager;
    [SerializeField] private Material reflectedNoteBodyMaterial;
    [SerializeField] private Material reflectedNoteArrowMaterial;

    [Header("Runtime")] public EnvironmentDescriptor Descriptor;
    public ColorSchemeSO ColorScheme;
    public TrackDefinitionsSO TrackDefinitions;
    // Owned on the context so boost boundary cursors rebuild before GLS timelines retime on BPM edits.

    public ColorBoostEventIndex ColorBoostEvents { get; } = new();



    private const string LegacyEnvironmentRemovalKey = "_environmentRemoval";

    private const string SettingsKey = "_settings";

    private const string GraphicsKey = "_graphics";

    private const string ScreenDisplacementKey = "_screenDisplacementEffectsEnabled";

    private const string MirrorGraphicsKey = "_mirrorGraphicsSettings";

    private bool? screenDisplacementOverride;
    private LowMirrorNoteRenderer lowMirrorNotes;

    public bool ScreenDisplacementEnabled => screenDisplacementOverride ?? Settings.Instance.ScreenDisplacement;

    public bool HasLegacyEnvironmentRemoval { get; private set; }

    public event Action OnEnvironmentUnloaded;
    public event Action<EnvironmentDescriptor> OnEnvironmentLoaded;
    // Environment overrides arrive after OnEnvironmentLoaded. Publish their final values separately so
    // renderers update without repeating the full environment-load lifecycle.
    public event Action<BloomFogParams> OnBloomFogParamsChanged;
    public event Action<ColorSchemeSO> OnColorSchemeChanged;
    public event Action<TrackDefinitionsSO> OnTrackDefinitionsChanged;
    public event Action<float> OnBeatmapTimingChanged;

    public void Start()
    {
        ColorScheme = ScriptableObject.CreateInstance<ColorSchemeSO>();
        TrackDefinitions = ScriptableObject.CreateInstance<TrackDefinitionsSO>();
        lowMirrorNotes = new LowMirrorNoteRenderer(
            this,
            cameraManager,
            reflectedNoteBodyMaterial,
            reflectedNoteArrowMaterial);
    }

    private void OnDestroy()
    {
        lowMirrorNotes?.Dispose();
        mirrorRenderer.SetMapMirrorPreset(null);
    }

    internal bool UsesFakeMirror => mirrorRenderer.UsesFakeMirror;

    public void SetEnvironment(EnvironmentDescriptor descriptor)
    {
        Descriptor = descriptor;
        HasLegacyEnvironmentRemoval = false;
        screenDisplacementOverride = null;
        mirrorRenderer.SetMapMirrorPreset(null);
        if (Descriptor != null)
        {
            // Heck's settings setter applies this difficulty override without changing the user's saved graphics preference.
            var graphics = BeatSaberSongContainer.Instance.MapDifficultyInfo.CustomData[SettingsKey]?[GraphicsKey];
            var displacement = graphics?[ScreenDisplacementKey];
            if (displacement != null && displacement.IsBoolean)
                screenDisplacementOverride = displacement.AsBool;
            if (graphics?[MirrorGraphicsKey] is JSONNumber mirrorPreset
                && mirrorPreset.AsDouble == mirrorPreset.AsInt)
                mirrorRenderer.SetMapMirrorPreset(mirrorPreset.AsInt);
            var listing = EnvironmentList.GetEnvironmentOrDefault(descriptor.ID);
            SetColorScheme(listing.ColorScheme);
            SetTrackDefinitions(listing.TrackDefinitions);
            Descriptor.Initialize(this);
            // Chroma's EnvironmentEnhancementManager permanently deactivates /Environment/GradientBackground
            // on every map load, and ChromaGLS mirrors that when the map declares it without requiring
            // Chroma, so any difficulty listing either mod never renders the prepass gradient in-game.
            // Maps without either mod keep it as the vanilla game renders it.
            if (MapDeclaresChromaFamily())
            {
                var gradientBackground = Descriptor.transform.Find("GradientBackground");
                if (gradientBackground != null)
                    gradientBackground.gameObject.SetActive(false);
            }
            var song = BeatSaberSongContainer.Instance;
            if (song.MapDifficultyInfo.CustomData.GetValueOrDefault(LegacyEnvironmentRemovalKey, null) is JSONArray removals)
            {
                HasLegacyEnvironmentRemoval = song.Map.MajorVersion == 2;
                foreach (var marker in Descriptor.ChromaIDMarkers)
                {
                    foreach (var removal in removals.Children)
                    {
                        var name = removal.Value;
                        var matches = HasLegacyEnvironmentRemoval
                            ? marker.name.Contains(name) && !(name == "TrackLaneRing" && marker.name.Contains("Big"))
                            : marker.ChromaID.Contains(name);
                        if (!matches)
                        {
                            continue;
                        }
                        marker.gameObject.SetActive(false);
                        break;
                    }
                }
            }
        }

        NotifyEnvironment();
    }

    public void NotifyEnvironment()
    {
        // Collider ribbon retention needs physical counts before its offscreen sources have visual containers.
        GLSEventCommon.ResetColorTransitionLightCounts();
        if (Descriptor != null)
        {
            var manager = Descriptor.LightColorGroupEffectManager;
            if (manager != null)
            {
                foreach (var entry in manager.IdToEffect)
                {
                    if (entry.Value != null)
                        GLSEventCommon.SetColorTransitionLightCount(entry.Key, entry.Value.Count);
                }
            }
            OnEnvironmentLoaded?.Invoke(Descriptor);
        }
        else
            OnEnvironmentUnloaded?.Invoke();
    }

    public int GetGlsLightCount(int groupId)

    {

        if (Descriptor == null

            || Descriptor.LightColorGroupEffectManager == null

            || !Descriptor.LightColorGroupEffectManager.IdToEffect.TryGetValue(groupId, out var effect)

            || effect == null)

        {

            return 0;

        }



        return effect.Count;

    }



    internal static bool MapDeclaresBasicChroma() => MapDeclaresCapability(

        name =>

        name.Equals("Chroma", StringComparison.OrdinalIgnoreCase)

        || name.Equals("Chroma Lighting Events", StringComparison.OrdinalIgnoreCase));



    private static bool MapDeclaresChromaFamily() => MapDeclaresCapability(

        name =>

        name.Equals("Chroma", StringComparison.OrdinalIgnoreCase)

        || name.Equals("ChromaGLS", StringComparison.OrdinalIgnoreCase));



    private static bool MapDeclaresCapability(Func<string, bool> matches)
    {
        var info = BeatSaberSongContainer.Instance.MapDifficultyInfo;
        return info.CustomRequirements.Any(matches) || info.CustomSuggestions.Any(matches);
    }

    public void NotifyBloomFogParamsChanged() => OnBloomFogParamsChanged?.Invoke(Descriptor.BloomFogParams);

    public void SetColorScheme(ColorSchemeSO colorScheme)
    {
        ColorScheme.Copy(colorScheme);
        // Map overrides mutate this active color-scheme copy. Point-definition bases must reference it to
        // observe those overrides.
        PointDataParsers.ColorScheme = ColorScheme;
        NotifyColorScheme();
    }

    public void NotifyColorScheme() => OnColorSchemeChanged?.Invoke(ColorScheme);

    public void SetTrackDefinitions(TrackDefinitionsSO trackDefinitions)
    {
        TrackDefinitions.Copy(trackDefinitions);
        // Share the active definition by reference so requirement checks can identify component-specific Basic Events.
        BeatSaberSongContainer.Instance.Map.RuntimeTrackDefinitions = TrackDefinitions;
        PaintSelectedObjects.TrackDefinitions = trackDefinitions;
        NotifyTrackDefinitions();
    }

    public void NotifyTrackDefinitions() => OnTrackDefinitionsChanged?.Invoke(TrackDefinitions);

    public void NotifyBeatmapTimingChanged(float jsonTime)
    {
        // Objects were retimed before this notification, so cached SongBpmTimes are already authoritative.
        ColorBoostEvents.RecomputeSongBpmTimes();
        GLSEventCommon.RecomputeColorTransitionTimings(jsonTime);
        OnBeatmapTimingChanged?.Invoke(jsonTime);
    }
}
