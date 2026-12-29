using static NitroMini.UiLanguage;

namespace NitroMini;

public partial class MainWindow
{
    private void QueueChange(Func<SettingsProfile, SettingsProfile> edit, bool apply, Action<bool> completed,
        LimitField? field = null)
    {
        queuedChanges++;
        pendingChanges = ProcessChange(pendingChanges, edit, apply, completed, field);
    }

    private async Task ProcessChange(Task previous, Func<SettingsProfile, SettingsProfile> edit, bool apply,
        Action<bool> completed, LimitField? field)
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
            bool active = field?.Read(before) != null;
            string? missing = null;
            if (apply)
            {
                if (field?.Apu is { } limit && !active)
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
                }
                if (field?.Check == ChangeOffset && !active)
                {
                    int baseline = await Task.Run(() =>
                    {
                        using var gpu = new Nvidia();
                        return gpu.ReadOffset().Value;
                    });
                    original = original with { Offset = baseline };
                }
                if (profile.Color.HasValue && !before.Color.HasValue)
                {
                    KeyboardPreset baseline = await Task.Run(() =>
                    {
                        using var acer = new AcerWmi();
                        return acer.ReadKeyboardPreset();
                    });
                    original = original with { Keyboard = baseline };
                }
                if (original != (saved.Original ?? RestorePoints.Empty) && !SaveSettings(saved with { Original = original })) return;
                if (!await Refresh(manual: edit(SettingsProfile.Empty))) return;
            }
            else if (field?.Check == ChangeOffset && active)
            {
                if (!await Refresh(manual: SettingsProfile.Empty with { Offset = original.Offset ?? 0 })) return;
                original = original with { Offset = null };
            }
            else if (field?.Check == ChangeGpu || field?.Check == ChangeGpuTemperature)
            {
                if (!await Refresh(manual: field.Write(SettingsProfile.Empty, 0))) return;
            }
            else if (field?.Apu is { } limit && active)
            {
                if (original.Apu.Get(limit) is float value)
                {
                    if (!await Refresh(restoreApu: (limit, value))) return;
                    original = original with { Apu = original.Apu.With(limit, null) };
                }
                else missing = T("Старая версия не сохранила исходный лимит APU. Перезагрузи ноутбук, чтобы прошивка вернула штатный лимит.",
                    "The previous version did not record the original APU limit. Restart the laptop to restore the firmware limit.");
            }
            else if (!profile.Color.HasValue && before.Color.HasValue)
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
