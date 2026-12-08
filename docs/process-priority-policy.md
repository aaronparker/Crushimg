# Process priority policy

Administrators can enforce the Crushimg process priority from the machine policy
location for both 64-bit and 32-bit app processes:

- Registry key: `HKLM\SOFTWARE\Policies\Crushimg`
- Registry value: `ProcessPriority`
- Registry type: `REG_DWORD`

Set `ProcessPriority` to `0` to enforce Normal priority or `1` to enforce Below
Normal priority. Below Normal is used only for Crushimg process scheduling; it
does not cap CPU use or enable Windows whole-process background mode.

Remove the `ProcessPriority` value to return control to the user's saved
preference. Remove the entire `Crushimg` policy key only if no other policy
values are configured for it.

Crushimg reads the 64-bit registry view and never writes the policy or requests
administrator elevation. A policy change takes effect at startup, when Settings
is opened, or when an optimization batch starts. Changes made during an active
batch take effect at the next refresh point.

Missing values are not enforced. Wrongly typed or unsupported values are
ignored and show a warning in Settings > Performance > Process priority.
Registry read failures are also ignored and leave the user's preference active.
