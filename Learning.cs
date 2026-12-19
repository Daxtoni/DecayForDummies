using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExileCore2;
using ExileCore2.Shared.Enums;
using ExileCore2.Shared.Nodes;
using Hexa.NET.ImGui;

namespace DecayForDummies;

// Collects what the explosions did, map by map, and adjusts the Decay per HP after each map.
public partial class DecayForDummies
{
    private const int MaxKeptMaps = 50; // as many as the setting allows
    private const int MaxKeptChanges = 200;
    private const int ShownChanges = 8;

    private LearnStore _store;
    private LearnData _learnData;
    private List<Verdict> _verdicts = [];

    private LearnData LearnedData
    {
        get
        {
            _store ??= new LearnStore(Path.Combine(ConfigDirectory, "learning.json"));
            return _learnData ??= _store.Load();
        }
    }

    private void Collect(UseRecord use, AreaInstance area)
    {
        if (!Settings.Learning.Enable || area == null || use.ToLesson() is not { } lesson)
            return;

        var map = LearnedData.Maps.FirstOrDefault(x => x.Hash == area.Hash);
        if (map == null)
            LearnedData.Maps.Add(map = new LearnMap { Hash = area.Hash, Name = area.Name, Level = area.RealLevel, Started = use.Time });
        map.Lessons.Add(lesson);
        if (!lesson.Auto)
            LearnFromManual(lesson.Rarity, map.Name);
    }

    /// <summary>The user knows better: a manual explosion that went very differently than expected resets the value right away.</summary>
    private void LearnFromManual(string rarity, string map)
    {
        if (!Learner.Rarities.Contains(rarity))
            return;

        var data = LearnedData;
        var verdict = Learner.AfterManual(rarity, ValueFor(rarity).Value, LessonsOf(data.Maps, rarity), x => ToTarget(x, Enum.Parse<MonsterRarity>(rarity)).Ratio,
            IgniteSecondsFor(rarity), out var forgetBefore);
        _verdicts = [.. _verdicts.Where(x => x.Rarity != rarity), verdict];
        if (!verdict.Changed || !Settings.Learning.ChangeValues)
            return;

        ValueFor(rarity).Value = verdict.Value;
        data.Changes.Add(new LearnChange(DateTimeOffset.Now, map, rarity, verdict.Current, verdict.Value, verdict.Reason, forgetBefore));
        _store.Save(data);
    }

    /// <summary>
    /// Oldest first, without what came before the last reset of the value. After a change to a build with or without ignite, the
    /// explosions from before it don't count either.
    /// </summary>
    private IEnumerable<Lesson> LessonsOf(IEnumerable<LearnMap> maps, string rarity)
    {
        var start = LearnedData.Changes.LastOrDefault(x => x.Rarity == rarity && x.ForgetBefore != null)?.ForgetBefore;
        var canIgnite = LearnedData.Maps.SelectMany(x => x.Lessons).Where(x => x.CanIgnite != null).MaxBy(x => x.At)?.CanIgnite;
        return maps.SelectMany(x => x.Lessons).Where(x => x.Rarity == rarity && (start == null || x.At >= start))
            .Where(x => x.CanIgnite == null || x.CanIgnite == canIgnite).OrderBy(x => x.At);
    }

    private float IgniteSecondsFor(string rarity) =>
        Settings.Trigger.CountBurn ? Settings.Trigger.BurnSecondsFor(Enum.Parse<MonsterRarity>(rarity)) : 0;

    /// <summary>Call after leaving a map.</summary>
    private void Learn()
    {
        var settings = Settings.Learning;
        if (!settings.Enable)
            return;

        var data = LearnedData;
        // A short visit to a map that was already counted is not a new fight.
        var fought = data.Maps.Where(x => x.Lessons.Count - x.Learned >= settings.MinExplosions).ToList();
        if (fought.Count > 0)
        {
            _verdicts = CheckAll();
            foreach (var verdict in _verdicts.Where(x => x.Changed && settings.ChangeValues))
            {
                ValueFor(verdict.Rarity).Value = verdict.Value;
                data.Changes.Add(new LearnChange(DateTimeOffset.Now, fought[^1].Name, verdict.Rarity, verdict.Current, verdict.Value, verdict.Reason));
            }
            foreach (var map in fought)
                map.Learned = map.Lessons.Count;
        }

        data.Maps.RemoveRange(0, Math.Max(0, data.Maps.Count - MaxKeptMaps));
        data.Changes.RemoveRange(0, Math.Max(0, data.Changes.Count - MaxKeptChanges));
        _store.Save(data);
    }

    private List<Verdict> CheckAll()
    {
        var settings = Settings.Learning;
        var fights = Learner.Fights(LearnedData, settings.Maps, settings.MinExplosions);
        return Learner.Rarities.Select(name =>
        {
            var rarity = Enum.Parse<MonsterRarity>(name);
            return Learner.Check(name, ValueFor(name).Value, LessonsOf(fights, name), x => ToTarget(x, rarity).Ratio, settings.KillGoal / 100f,
                IgniteSecondsFor(name), LearnedData.Changes.LastOrDefault(x => x.Rarity == name)?.At);
        }).ToList();
    }

    private RangeNode<float> ValueFor(string rarity) => rarity switch
    {
        "Magic" => Settings.Trigger.MagicDecayPerHp,
        "Rare" => Settings.Trigger.RareDecayPerHp,
        "Unique" => Settings.Trigger.UniqueDecayPerHp,
        _ => Settings.Trigger.NormalDecayPerHp,
    };

    private void DrawLearning()
    {
        ImGui.SeparatorText("Learning");
        var settings = Settings.Learning;
        if (!settings.Enable)
        {
            ImGui.TextUnformatted("Off");
            return;
        }

        var data = LearnedData;
        var fights = Learner.Fights(data, settings.Maps, settings.MinExplosions);
        ImGui.TextUnformatted($"Learning from {fights.Count} maps with {fights.Sum(x => x.Lessons.Count)} explosions. The values are checked when you leave a map, and after a manual explosion.");
        foreach (var x in _verdicts)
            ImGui.TextUnformatted($"{NameOf(x.Rarity)}: {(x.Changed ? $"{x.Current:0.000} -> {x.Value:0.000}" : $"{x.Current:0.000}")}, {x.Reason}");

        if (data.Changes.Count > 0 && ImGui.TreeNode("Last changes"))
        {
            foreach (var x in data.Changes.AsEnumerable().Reverse().Take(ShownChanges))
                ImGui.TextUnformatted($"{x.At:HH:mm} {x.Map}: {NameOf(x.Rarity)} {x.From:0.000} -> {x.To:0.000}, {x.Reason}");
            ImGui.TreePop();
        }

        if (ImGui.Button("Forget what was learned"))
        {
            data.Maps.Clear();
            data.Changes.Clear();
            _verdicts = [];
            _store.Save(data);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("For a new build or much better gear. The values stay as they are now.");
        if (data.Maps.LastOrDefault()?.Lessons.LastOrDefault()?.CanIgnite == false)
            ImGui.TextWrapped("Your character can't ignite (an item or passive turns it off), so only the explosion itself counts.");
        if (_store.Error is { } error)
            ImGui.TextWrapped(error);
    }

    private static string NameOf(string rarity) => rarity == "White" ? "Normal" : rarity;
}
