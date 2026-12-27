using System.Globalization;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Skyrim;

namespace DragonbornsLedger.Core.Records;

public static class EnchantmentFormatter
{
    public static EnchantmentEffectView FormatEffect(
        string effectName,
        string? rawDescription,
        ActorValue primaryAv,
        float magnitude,
        int duration,
        int area,
        MagicEffectArchetype.TypeEnum archetype)
    {
        var magStr = FormatNumber(magnitude);
        var durStr = duration.ToString(CultureInfo.InvariantCulture);
        var areaStr = area.ToString(CultureInfo.InvariantCulture);

        // Plain English wording for common Skyrim armor enchantments.
        var plain = TryBuildPlainWording(primaryAv, magnitude, duration, archetype, effectName);
        if (plain is not null)
        {
            return new EnchantmentEffectView(effectName, plain);
        }

        // Fall back to MGEF description with real <mag>, <dur>, <area> numbers substituted.
        if (!string.IsNullOrWhiteSpace(rawDescription))
        {
            var text = rawDescription;
            text = Regex.Replace(text, @"<mag>", magStr, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<dur>", durStr, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<area>", areaStr, RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"\s+", " ").Trim();
            return new EnchantmentEffectView(effectName, text);
        }

        if (magnitude > 0.001f)
        {
            return duration > 0
                ? new EnchantmentEffectView(effectName, $"Magnitude {magStr} for {durStr}s")
                : new EnchantmentEffectView(effectName, $"Magnitude {magStr}");
        }

        return new EnchantmentEffectView(effectName, effectName);
    }

    private static string? TryBuildPlainWording(
        ActorValue av,
        float mag,
        int duration,
        MagicEffectArchetype.TypeEnum archetype,
        string effectName)
    {
        if (av == ActorValue.WaterBreathing ||
            effectName.Equals("Waterbreathing", StringComparison.OrdinalIgnoreCase))
        {
            return "Breathe underwater";
        }

        if (av == ActorValue.MovementNoiseMult ||
            effectName.Equals("Muffle", StringComparison.OrdinalIgnoreCase))
        {
            return "Quieter footsteps";
        }

        var absMag = MathF.Abs(mag);
        if (absMag < 0.001f)
        {
            return null;
        }

        var m = FormatNumber(absMag);
        var isValueMod = archetype is MagicEffectArchetype.TypeEnum.ValueModifier
            or MagicEffectArchetype.TypeEnum.PeakValueModifier
            or MagicEffectArchetype.TypeEnum.DualValueModifier;

        if (!isValueMod)
        {
            return null;
        }

        return av switch
        {
            ActorValue.Health => $"+{m} health",
            ActorValue.Magicka => $"+{m} magicka",
            ActorValue.Stamina => $"+{m} stamina",
            ActorValue.CarryWeight => $"Carry {m} more",
            ActorValue.DamageResist => $"+{m} armor rating",
            ActorValue.UnarmedDamage => $"+{m} unarmed damage",
            ActorValue.HealRate or ActorValue.HealRateMult => $"Health regenerates {m}% faster",
            ActorValue.MagickaRate or ActorValue.MagickaRateMult => $"Magicka regenerates {m}% faster",
            ActorValue.StaminaRate or ActorValue.StaminaRateMult => $"Stamina regenerates {m}% faster",
            ActorValue.ResistFire => $"{m}% less fire damage",
            ActorValue.ResistFrost => $"{m}% less frost damage",
            ActorValue.ResistShock => $"{m}% less shock damage",
            ActorValue.ResistMagic => $"{m}% less spell damage",
            ActorValue.PoisonResist => $"{m}% poison resistance",
            ActorValue.ResistDisease => $"{m}% disease resistance",
            ActorValue.OneHanded or ActorValue.OneHandedModifier => $"+{m}% one-handed damage",
            ActorValue.TwoHanded or ActorValue.TwoHandedModifier => $"+{m}% two-handed damage",
            ActorValue.Archery or ActorValue.MarksmanModifier => $"+{m}% bow damage",
            ActorValue.Block or ActorValue.BlockModifier => $"Block {m}% more",
            ActorValue.Smithing or ActorValue.SmithingModifier => $"Smithing {m}% better",
            ActorValue.Alchemy or ActorValue.AlchemyModifier => $"Potions {m}% stronger",
            ActorValue.Enchanting or ActorValue.EnchantingModifier => $"Enchanting {m}% stronger",
            ActorValue.HeavyArmor or ActorValue.HeavyArmorModifier => $"+{m} Heavy Armor skill",
            ActorValue.LightArmor or ActorValue.LightArmorModifier => $"+{m} Light Armor skill",
            ActorValue.Sneak or ActorValue.SneakingModifier => $"{m}% harder to detect",
            ActorValue.Lockpicking or ActorValue.LockpickingModifier => $"Lockpicking {m}% easier",
            ActorValue.Pickpocket or ActorValue.PickpocketModifier => $"Pickpocketing {m}% easier",
            ActorValue.Speech or ActorValue.SpeechcraftModifier => $"Prices {m}% better",
            ActorValue.AlterationModifier => $"Alteration spells cost {m}% less",
            ActorValue.ConjurationModifier => $"Conjuration spells cost {m}% less",
            ActorValue.DestructionModifier => $"Destruction spells cost {m}% less",
            ActorValue.IllusionModifier => $"Illusion spells cost {m}% less",
            ActorValue.RestorationModifier => $"Restoration spells cost {m}% less",
            _ => duration > 0 ? $"+{m} {av} ({duration}s)" : null
        };
    }

    private static string FormatNumber(float v)
    {
        var rounded = MathF.Round(v);
        if (MathF.Abs(v - rounded) < 0.05f)
        {
            return ((int)rounded).ToString(CultureInfo.InvariantCulture);
        }

        return v.ToString("0.#", CultureInfo.InvariantCulture);
    }
}
