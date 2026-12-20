using System.Collections;
using System.Linq;
using Beatmap.Base;
using Beatmap.Enums;
using Beatmap.Info;
using NUnit.Framework;
using SimpleJSON;
using Tests.Infrastructure;
using UnityEngine;
using UnityEngine.TestTools;

namespace Tests.Editor
{
    public class PlaybackPausePoolTest : TestBase
    {
        private bool previousAnimations;
        private bool previousClockEnabled;
        private int previousChunkDistance;
        private UIMode mode;
        private CameraManager cameras;
        private AudioTimeSyncController clock;

        protected override IEnumerator OnMapLoaded()
        {
            previousAnimations = Settings.Instance.Animations;
            previousChunkDistance = Settings.Instance.ChunkDistance;
            var atsc = Object.FindAnyObjectByType<AudioTimeSyncController>();
            if (atsc != null)
                previousClockEnabled = atsc.enabled;
            yield break;
        }

        protected override void CleanupTestObjects()
        {
        }

        [UnityTest]
        public IEnumerator PauseDoesNotPopulateInactiveBasicEventGrid(
            [Values(UIModeType.Normal, UIModeType.Preview, UIModeType.Playing)] UIModeType uiMode)
        {
            yield return LoadPauseMap();
            mode.SetUIMode(uiMode, false);
            clock.MoveToJsonTime(40f);
            yield return null;
            var events = Object.FindAnyObjectByType<EventGridContainer>(FindObjectsInactive.Include);
            Assert.That(events.isActiveAndEnabled, Is.False);
            Assert.That(events.MapObjects.Count, Is.EqualTo(3));
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, 40f);
            TestUtils.AdvanceDeterministicPlaybackAtSongBpmTime(clock, 149.1f);
            yield return null;
            // Remove the edit nodes while gameplay is running to reproduce the captured pause's missing nodes.
            events.RefreshPool(0f, 0f, true);
            Assert.That(events.LoadedContainers, Is.Empty);
            var spawnedOnPause = 0;
            void CountSpawn(Beatmap.Base.BaseObject _) => spawnedOnPause++;
            events.OnContainerSpawned += CountSpawn;
            try
            {
                TestUtils.PauseDeterministicPlayback(clock);
                yield return null;
                Assert.That(spawnedOnPause, Is.Zero,
                    "Pausing gameplay must not instantiate nodes and labels for an inactive Basic Events grid.");
            }
            finally
            {
                events.OnContainerSpawned -= CountSpawn;
            }
        }

        [UnityTest]
        public IEnumerator PausedEventNodesAreAvailableWhenTheirGridIsVisible(
            [Values(false, true)] bool visibleDuringPause)
        {
            yield return LoadPauseMap();
            var editing = Object.FindAnyObjectByType<EditModeContext>();
            var events = Object.FindAnyObjectByType<EventGridContainer>(FindObjectsInactive.Include);
            editing.EditingMode = EditingMode.BasicEvent;
            clock.MoveToJsonTime(149.1f);
            yield return null;
            Assert.That(events.LoadedContainers.Count, Is.EqualTo(3));
            if (!visibleDuringPause)
                editing.EditingMode = EditingMode.Gameplay;

            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, 149.1f);
            events.RefreshPool(0f, 0f, true);
            TestUtils.PauseDeterministicPlayback(clock);
            editing.EditingMode = EditingMode.BasicEvent;
            yield return null;

            Assert.That(events.LoadedContainers.Count, Is.EqualTo(3),
                "Visible Basic Event nodes must be restored even when pausing and reopening the grid in the same chunk.");
            foreach (var node in events.MapObjects)
                Assert.That(events.LoadedContainers.ContainsKey(node), Is.True);
        }

        // At 300 BPM the 0.5-second floor approach spans 2.5 beats, more than the constant 2-beat spawn
        // lead. A stopped seek landing inside the already-started approach must find the container.
        [UnityTest]
        public IEnumerator StoppedSeekInsideHalfSecondApproachFindsBombContainer()
        {
            yield return LoadHighBpmMap();
            var notes = Object.FindAnyObjectByType<NoteGridContainer>();
            var bomb = notes.MapObjects.Single();
            clock.enabled = false;
            clock.SongAudioSource.Stop();
            mode.SetUIMode(UIModeType.Preview, false);
            cameras.SelectCamera(CameraType.Playing);
            // Let the callback controller's LateUpdate install the preview spawn offset before seeking.
            yield return null;
            yield return null;

            var halfJump = AssertApproachFixture(notes, bomb);

            var approachStart = bomb.SongBpmTime - halfJump - ApproachFloorBeats;
            // Beat 9.75 is 0.25 beats (50 ms) into the bomb's visible approach window [9.5, 12).
            clock.MoveToSongBpmTime(approachStart + 0.25f);
            yield return null;
            yield return null;

            Assert.That(notes.LoadedContainers.ContainsKey(bomb), Is.True,
                "The bomb's 0.5-second floor approach has already begun, so its container must exist; "
                    + "a constant 2-beat spawn lead only creates it half a beat later.");
            var container = notes.LoadedContainers[bomb];
            Assert.That(container.Animator.LocalTarget.gameObject.activeSelf, Is.True,
                "The bomb is inside its visible floor window and must render.");
        }

        // Playback must spawn the container before the visible floor approach starts, not only paused seeks.
        [UnityTest]
        public IEnumerator PlaybackInsideHalfSecondApproachSpawnsBombContainer()
        {
            yield return LoadHighBpmMap();
            var notes = Object.FindAnyObjectByType<NoteGridContainer>();
            var bomb = notes.MapObjects.Single();
            mode.SetUIMode(UIModeType.Playing, false);
            cameras.SelectCamera(CameraType.Playing);
            yield return null;
            yield return null;

            var halfJump = AssertApproachFixture(notes, bomb);

            var approachStart = bomb.SongBpmTime - halfJump - ApproachFloorBeats;
            clock.MoveToSongBpmTime(approachStart - 0.5f);
            TestUtils.StartDeterministicPlaybackAtSongBpmTime(clock, approachStart - 0.5f);
            yield return TestUtils.AdvanceDeterministicPlaybackAndSettle(clock, approachStart + 0.25f);

            Assert.That(notes.LoadedContainers.ContainsKey(bomb), Is.True,
                "Playback must spawn the bomb container before its visible floor approach begins.");
            var container = notes.LoadedContainers[bomb];
            Assert.That(container.Animator.LocalTarget.gameObject.activeSelf, Is.True,
                "The bomb is inside its visible floor window and must render during playback.");
        }

        private const float ApproachFloorBeats = Track.FloorDurationSeconds * 300f / 60f;

        // Spawn timing is driven by the difficulty NJS jump duration; the playback callback leads it
        // with Max(note jump, NJS offset), so the visible approach window derives from the provider.
        private static float AssertApproachFixture(NoteGridContainer notes, BaseNote bomb)
        {
            var vNjs = Object.FindAnyObjectByType<VariableNJSProvider>();
            Assert.That(bomb.Type, Is.EqualTo((int)NoteType.Bomb), "Fixture must contain a bomb.");
            Assert.That(bomb.SongBpmTime, Is.EqualTo(16f).Within(0.001f));
            Assert.That(vNjs.HalfJumpDurationInBeats, Is.EqualTo(4f).Within(0.001f),
                "NJS 15 at 300 BPM must give a 4-beat half jump so the bomb's jump starts at beat 12.");
            Assert.That(ApproachFloorBeats, Is.EqualTo(2.5f).Within(0.001f),
                "The 0.5-second floor approach must span 2.5 beats at 300 BPM.");
            return vNjs.HalfJumpDurationInBeats;
        }

        private IEnumerator LoadHighBpmMap()
        {
            Settings.Instance.Animations = true;
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(@"
                    {
                        ""version"":""3.3.0"",
                        ""bpmEvents"":[{""b"":0,""m"":300}],
                        ""bombNotes"":[{""b"":16,""x"":1,""y"":1}]
                    }"),
                beatsPerMinute: 300f,
                environmentName: "DefaultEnvironment",
                songLengthSeconds: 60,
                difficultyInfo: new InfoDifficulty(new InfoDifficultySet { Characteristic = "Standard" })
                {
                    Difficulty = "ExpertPlus",
                    NoteJumpSpeed = 15f,
                    NoteStartBeatOffset = 0f,
                    LightshowFileName = "MissingTestLightshow.dat"
                });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            previousClockEnabled = clock.enabled;
        }

        private IEnumerator LoadPauseMap()
        {
            Settings.Instance.Animations = true;
            Settings.Instance.ChunkDistance = 2;
            yield return TestUtils.ReloadMap(
                3,
                JSON.Parse(@"{""version"":""3.3.0"",""basicBeatmapEvents"":[
                    {""b"":145,""et"":1,""i"":1,""f"":1},
                    {""b"":146,""et"":1,""i"":5,""f"":1},
                    {""b"":147,""et"":1,""i"":1,""f"":1}]}"),
                beatsPerMinute: 150f,
                songLengthSeconds: 240);
            TestUtils.CaptureCurrentMapAsSharedBaseline();
            mode = Object.FindAnyObjectByType<UIMode>();
            cameras = Object.FindAnyObjectByType<CameraManager>();
            clock = Object.FindAnyObjectByType<AudioTimeSyncController>();
            var editing = Object.FindAnyObjectByType<EditModeContext>();
            editing.EditingMode = EditingMode.BasicEvent;
            yield return null;
            editing.EditingMode = EditingMode.Gameplay;
        }

        [UnityTearDown]
        public IEnumerator RestoreEditor()
        {
            if (clock != null)
            {
                if (clock.IsPlaying)
                    TestUtils.PauseDeterministicPlayback(clock);
                clock.enabled = previousClockEnabled;
            }
            if (mode != null)
            {
                mode.SetUIMode(UIModeType.Normal, false);
                cameras.SelectCamera(CameraType.Editing);
            }
            Settings.Instance.Animations = previousAnimations;
            Settings.Instance.ChunkDistance = previousChunkDistance;
            yield return TestUtils.ReloadMap(3, new JSONObject { ["version"] = "3.3.0" });
            TestUtils.CaptureCurrentMapAsSharedBaseline();
        }
    }
}
