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
                if (field?.Check == ChangeCpuClock && !active)
                    original = original with { Clock = await Task.Run(ProcessorClock.Read) };
                if (field?.Check == ChangeGpuPower && !active)
                {
                    var baseline = await Task.Run(() =>
                    {
                        using var gpu = new Nvidia();
                        return gpu.ReadPower().Milliwatts;
                    });
                    if (baseline == null) throw new InvalidOperationException(T("Лимит GPU недоступен", "GPU power limit unavailable"));
                    original = original with { GpuMilliwatts = baseline };
                }
                if ((field?.Check == ChangeCpuPower && before.CpuPower == null) ||
                    (field?.Check == ChangeTemperature && !active))
                {
                    var baseline = await Task.Run(() =>
                    {
                        using var apu = new Apu();
                        return apu.ReadLimits();
                    });
                    original = original with { Apu = original.Apu.Capture(baseline, before, field.Check == ChangeTemperature) };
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
            else if (field?.Check == ChangeCpuClock && active)
            {
                if (original.Clock == null || !await Refresh(restore: RestorePoints.Empty with { Clock = original.Clock })) return;
                original = original with { Clock = null };
            }
            else if (field?.Check == ChangeGpuPower && active)
            {
                if (original.GpuMilliwatts == null ||
                    !await Refresh(restore: RestorePoints.Empty with { GpuMilliwatts = original.GpuMilliwatts })) return;
                original = original with { GpuMilliwatts = null };
            }
            else if (field?.Check == ChangeCpuPower && active)
            {
                var power = original.Apu with { Temperature = null };
                if (before.CpuPower == null)
                {
                    power = new(null, before.Spl.HasValue ? power.Spl : null, before.Fpl.HasValue ? power.Fpl : null);
                    if (before.Spl.HasValue && power.Spl == null || before.Fpl.HasValue && power.Fpl == null)
                        missing = T("Для восстановления лимитов перезагрузите ноутбук.",
                            "Restart the laptop to restore the power limits.");
                }
                else if (!power.CanRestorePower)
                    throw new InvalidOperationException(T("Нет исходных лимитов CPU", "Original CPU power limits unavailable"));
                if (power != default && !await Refresh(restore: RestorePoints.Empty with { Apu = power })) return;
                original = original with { Apu = new(original.Apu.Temperature, null, null) };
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
            else if (field?.Check == ChangeTemperature && active)
            {
                if (original.Apu.Temperature is float value)
                {
                    if (!await Refresh(restore: RestorePoints.Empty with { Apu = new(value, null, null) })) return;
                    original = original with { Apu = original.Apu with { Temperature = null } };
                }
                else missing = T("Старая версия не сохранила исходный лимит APU. Перезагрузи ноутбук, чтобы прошивка вернула штатный лимит.",
                    "The previous version did not record the original APU limit. Restart the laptop to restore the firmware limit.");
            }
            else if (!profile.Color.HasValue && before.Color.HasValue)
            {
                if (original.Keyboard is { IsValid: true } baseline)
                {
                    if (!await Refresh(restore: RestorePoints.Empty with { Keyboard = baseline })) return;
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
