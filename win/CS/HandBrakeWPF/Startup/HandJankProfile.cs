namespace HandBrakeWPF.Startup
{
    using System;
    using System.IO;
    using System.Linq;
    using System.Text.Json;
    using System.Text.Json.Nodes;

    internal static class HandJankProfile
    {
        public static void ImportOnFirstRun(string destination)
        {
            string installedProfile = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HandBrake");
            if (!Directory.Exists(installedProfile))
            {
                return;
            }

            Directory.CreateDirectory(destination);
            string settings = Path.Combine(destination, "settings.json");
            string installedSettings = Path.Combine(installedProfile, "settings.json");
            if (!File.Exists(settings) && File.Exists(installedSettings))
            {
                var copy = JsonNode.Parse(File.ReadAllText(installedSettings)).AsObject();
                copy["ClearCompletedFromQueue"] = false;
                copy["ShowAddAllToQueue"] = true;
                copy["ShowAddSelectionToQueue"] = true;
                copy["updateStatus"] = false;
                File.WriteAllText(settings, copy.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }

            string presets = Path.Combine(destination, "presets.json");
            string installedPresets = Path.Combine(installedProfile, "presets.json");
            if (!File.Exists(presets) && File.Exists(installedPresets))
            {
                var copy = JsonNode.Parse(File.ReadAllText(installedPresets)).AsObject();
                AddStereoPreset(copy["PresetList"].AsArray());
                File.WriteAllText(presets, copy.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
        }

        private static bool AddStereoPreset(JsonArray entries)
        {
            foreach (JsonNode entry in entries)
            {
                if (entry?["ChildrenArray"] is JsonArray children && AddStereoPreset(children))
                {
                    return true;
                }
            }

            JsonNode defaultPreset = entries.FirstOrDefault(entry => entry?["Type"]?.GetValue<int>() == 1 &&
                entry["Default"]?.GetValue<bool>() == true && entry["AudioList"] is JsonArray);
            if (defaultPreset is null)
            {
                return false;
            }

            const string Name = "HandJank English AAC Stereo";
            if (entries.Any(entry => entry?["PresetName"]?.GetValue<string>() == Name))
            {
                return true;
            }

            var stereo = defaultPreset.DeepClone();
            stereo["PresetName"] = Name;
            stereo["PresetDescription"] = "Video settings from your default preset with one English AAC stereo track at 192 kbps.";
            stereo["Default"] = false;
            stereo["AudioLanguageList"] = new JsonArray(JsonValue.Create("eng"));
            stereo["AudioTrackSelectionBehavior"] = "first";
            stereo["AudioSecondaryEncoderMode"] = false;
            stereo["AudioList"] = new JsonArray(new JsonObject
            {
                ["AudioEncoder"] = "av_aac",
                ["AudioMixdown"] = "stereo",
                ["AudioBitrate"] = 192,
                ["AudioSamplerate"] = "auto"
            });
            entries.Add(stereo);
            return true;
        }
    }
}
