# Process priority settings and administrator enforcement

Status: ready-for-agent

## Priority model

Expose Normal and Low radio-button choices in a Process priority expander
under Settings > Performance.

Normal maps to Windows Normal process priority. Low maps to Windows
BelowNormal, not Idle or whole-process background processing mode. Normal is
the default for users without a saved preference.

The preferred priority is saved per user using the existing packaged and
unpackaged settings stores. Apply priority at startup and immediately when
the user changes it, including during active optimization.

Priority applies to the entire ImageTrim process, including its UI threads.
Current optimization runs in-process, so this also covers optimization work.
There is no external-optimizer launch path to modify in this feature.

This is CPU scheduling preference, not a CPU utilization cap or a memory/disk
resource limit. Low may reduce UI responsiveness under contention.

Use the glossary terms Preferred priority, Enforced priority, and Effective
priority to distinguish user choice, administrator requirement, and actual
Windows process state.

## Administrator policy contract

Read the machine's 64-bit registry view:

- Key: `HKLM\SOFTWARE\Policies\ImageTrim`
- Value name: `ProcessPriority`
- Type: `REG_DWORD`
- Value `0`: enforce Normal.
- Value `1`: enforce Low.

Only these correctly typed values constitute enforcement. The app reads
policy without writing HKLM or requesting elevation. Administrators deploy
the value using their existing management tools. An ADMX template is out
of scope.

A valid policy overrides the preferred priority. Select the enforced option,
disable both radio buttons, and display "Managed by your administrator."
Preserve the user's preference so it resumes when policy is removed.

Read or refresh policy at startup, when opening Settings, and before starting
each optimization batch. Apply a detected change immediately. There is no
registry watcher; policy changes during an active batch otherwise wait for
the next refresh point.

Provide administrator documentation for setting both values and removing the
value, including the registry view and refresh behaviour.

## Policy and application failures

A missing policy key or value leaves control to the user without a warning.

A wrongly typed or unsupported value is ignored. Enable the controls, use the
preferred priority, and log and display a configuration warning.

If reading policy fails, treat policy as unset, enable the controls, and use
the preferred priority. Do not retain an earlier enforced value for that
refresh. Log and display a policy-read warning. This is a deliberate
availability-first decision: unreadable policy does not enforce priority.

If applying priority fails, log and display the failure and identify the
actual effective priority. Preserve the user's preferred priority and keep
it selected when unmanaged. Under valid policy, keep the enforced option
selected and disabled even if application fails.

Retry unsuccessful priority application at the agreed refresh points.
Failures must never block, cancel, pause, or otherwise prevent image
optimization. Do not report successful application when Windows rejected it.

## Warning placement

All priority-related warnings appear inside
Settings > Performance > Process priority, directly below the Normal/Low
radio buttons, using an inline warning InfoBar and the existing localization
and logging conventions.

This includes invalid-policy, unreadable-policy, and priority-application
warnings. Application warnings state the actual effective priority.

Warnings are visible when the expander is expanded. Do not introduce warning
dialogs or use a page-wide banner for these warnings. Clear obsolete warnings
when the relevant condition is successfully resolved.

## Acceptance criteria

- With no policy, Normal is the initial default; either choice persists per
  user and applies immediately, including during a running batch.
- Valid DWORD `0` and `1` enforce the corresponding priority and disable the
  controls without overwriting the user's saved preference.
- Removing policy restores the saved preference at the next refresh.
- A policy change is detected at each specified refresh point.
- Both supported app architectures use the same 64-bit policy location.
- Unsupported values and wrong types produce an inline warning and leave
  the user in control.
- Policy-read failures also leave the user in control, even after a previous
  successful enforced-policy read.
- Priority-application failures preserve the requested selection, report the
  actual priority, and never prevent optimization.
- Recovery removes obsolete warnings and retries application as specified.
- Existing optimization safety checks and settings behaviour are unchanged.
- Preferred, enforced, and effective priorities are not conflated in UI state
  or persistence.

## Context and source

Current optimization runs through `Task.Run` in
`src\ImageOptimizer.Core\ImageOptimizationService.cs`. Settings use
`SettingsStore` for packaged builds and `FileSettingsStore` for unpackaged
builds.

Microsoft documents BelowNormal as CPU scheduling priority and discourages
whole-process background mode for interactive applications:
[SetPriorityClass](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setpriorityclass).

See [Appearance settings and categories](..\appearance-settings\spec.md) for
the Settings organization.

This specification records the confirmed design interview; it does not
represent an implemented feature.
