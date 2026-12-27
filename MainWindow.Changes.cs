using static NitroMini.UiLanguage;

namespace NitroMini;

public partial class MainWindow
{
    private static ApuLimit? ToApuLimit(Override kind) => kind switch
    {
        Override.Temperature => ApuLimit.Temperature,
        Override.Stapm => ApuLimit.Stapm,
        Override.Spl => ApuLimit.Spl,
        Override.Fpl => ApuLimit.Fpl,
        _ => null
    };

    private void QueueChange(Func<SettingsProfile, SettingsProfile> edit, bool apply, Action<bool> completed,
        Override affected = Override.None)
    {
        queuedChanges++;
        pendingChanges = ProcessChange(pendingChanges, edit, apply, completed, affected);
    }

    private async Task ProcessChange(Task previous, Func<SettingsProfile, SettingsProfile> edit, bool apply,
        Action<bool> completed, Override affected)
    {
        bool success = false;
        try
        {
            await previous;
            await pendingPoll;
            if (closing) return;
            SettingsProfile before = saved.Profile ?? SettingsProfile.Empty;
            SettingsProfile profile = edit(before);
            RestorePoints original = saved.Original ?? RestorePoints.Empty;
            ApuLimit? apuLimit = ToApuLimit(affected);
            string? missing = null;
            if (apply)
            {
                if (apuLimit is { } limit && !before.Overrides(limit))
                {
                    float? value = await Task.Run(() =>
                    {
                        using var apu = new Apu();
                        return apu.ReadLimits().Get(limit);
                    });
                    if (value is not > 0)
                        throw new InvalidOperationException(T("Не удалось прочитать исходный лимит APU.",
                            "Could not read the original APU limit."));
                    original = original with { Apu = original.Apu.With(limit, value) };
                    if (!SaveSettings(saved with { Original = original })) return;
                }
                if (affected == Override.Keyboard && !before.Color.HasValue)
                {
                    KeyboardPreset baseline = await Task.Run(() =>
                    {
                        using var acer = new AcerWmi();
                        return acer.ReadKeyboardPreset();
                    });
                    original = original with { Keyboard = baseline };
                    if (!SaveSettings(saved with { Original = original })) return;
                }
                if (!await Refresh(manual: edit(SettingsProfile.Empty))) return;
            }
            else if (affected == Override.Gpu)
            {
                if (!await Refresh(manual: SettingsProfile.Empty with { Gpu = 0 })) return;
            }
            else if (affected == Override.GpuTemperature)
            {
                if (!await Refresh(manual: SettingsProfile.Empty with { GpuTemperature = 0 })) return;
            }
            else if (apuLimit is { } limit && before.Overrides(limit))
            {
                if (original.Apu.Get(limit) is float value)
                {
                    if (!await Refresh(restoreApu: (limit, value))) return;
                    original = original with { Apu = original.Apu.With(limit, null) };
                }
                else missing = T("Старая версия не сохранила исходный лимит APU. Перезагрузи ноутбук, чтобы прошивка вернула штатный лимит.",
                    "The previous version did not record the original APU limit. Restart the laptop to restore the firmware limit.");
            }
            else if (affected == Override.Keyboard && before.Color.HasValue)
            {
                if (original.Keyboard is { IsValid: true } baseline)
                {
                    if (!await Refresh(restoreKeyboard: baseline)) return;
                    original = original with { Keyboard = null };
                }
                else missing = T("Старая версия не сохранила прежнюю подсветку. После снятия галочки её можно задать заново.",
                    "The previous version did not record the original lighting. You can set it again after clearing the checkbox.");
            }
            success = SaveSettings(saved with { Profile = profile.IsEmpty ? null : profile, Original = original });
            if (success && missing != null && !closing) ShowError(missing);
        }
        catch (Exception ex)
        {
            if (!closing) ShowError(ex.Message);
        }
        finally
        {
            completed(success);
            queuedChanges--;
            if (closing && queuedChanges == 0 && !refreshing) Close();
        }
    }
}
