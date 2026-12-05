# Codex Profile Switcher — design

## Intent

Create a small Windows desktop manager so the user can choose a ChatGPT/Codex login or a saved API provider and use that profile with Codex in VS Code and the terminal. The user can add profiles, complete a new ChatGPT login through Codex's official browser flow, and add several API configurations with their own provider, endpoint, model, and key.

## Goals

- Keep each ChatGPT login or API configuration in its own Codex profile home.
- Offer the existing default Codex home as an optional profile when it already contains a login, without moving or rewriting that data.
- Make the selected profile usable from Codex CLI and the VS Code extension.
- Let the user add, rename, select, and remove profiles without exposing saved secrets in the interface or logs.
- Add profiles through the supported Codex CLI login flow or by entering API provider details.
- Removing a profile from the manager only removes its list entry; deleting profile data is a separate explicit action.
- Provide a simple desktop shortcut to open the manager.
- Investigate and report whether the same profile can be selected reliably in the Windows ChatGPT/Codex desktop app.

## Non-goals

- Building a replacement chat client.
- Managing browser sessions for ChatGPT web.
- Claiming support for all third-party API providers or all ChatGPT app features.
- Silently terminating running editors or shells.

## Constraints and safety

- The machine has Codex CLI 0.173.0, the OpenAI Codex VS Code extension, Windows PowerShell 5.1, and Python 3.15; no .NET SDK or Node.js was found during discovery.
- Codex supports `CODEX_HOME` for isolating state. The CLI and VS Code extension share cached credentials when launched in the same environment. Custom model providers can be configured in the user-level Codex config.
- ChatGPT login must use Codex's supported browser flow. API keys must not be written to logs or shown after entry. Prefer Windows-protected storage for API secrets; do not copy one profile's credential into another.
- The initial custom-provider form supports endpoints compatible with Codex's OpenAI Responses API configuration. Other wire protocols are outside the first version unless validated against the installed Codex release.
- Running processes cannot have their environment changed retroactively. A profile switch must make this clear and offer a safe relaunch path; never force-kill a process with unsaved work.
- ChatGPT desktop app support is not established by the official shared-login documentation and must be validated. If it cannot follow the selected `CODEX_HOME`, clearly disclose the limitation instead of claiming a global switch.
- The app should avoid altering the user's existing default Codex data during setup.

## Approaches considered

1. **Per-profile `CODEX_HOME` and manager-launched clients (recommended).** Store each profile in its own home, and launch Codex/VS Code/terminal with that profile's environment. This matches Codex's supported isolation mechanism and keeps credentials separated. Existing processes need a safe restart; desktop-app compatibility needs verification.
2. **Replace the current shared Codex authentication/config in place.** This could make ordinary launches appear to switch globally, but it risks overwriting existing credentials and state and cannot change already-running processes. Rejected because it is harder to reverse and less safely isolated.
3. **Make a standalone chat application.** This would not switch the user's installed Codex clients. Rejected because it does not meet the requested workflow.

The user selected a separate profile for every account or API option. The implementation should proceed with approach 1.

## Initial behavior

The main window shows the saved profiles, their type (ChatGPT login or API), and which profile is selected. Actions include **Add ChatGPT account**, **Add API provider**, **Use profile**, and **Open Codex/VS Code/terminal**. If the existing default Codex home contains a login, the manager can register it in place as a profile; it must not relocate that data automatically. Adding a ChatGPT account runs `codex login` with that profile's `CODEX_HOME` and lets the official browser flow complete. Adding an API profile collects a display name, provider name, Responses API base URL, model, and secret key; it creates provider config for that profile and keeps the key in Windows-protected storage, supplied only to processes launched with that profile. Removing a profile does not delete its files or secret; a separate deletion action requires explicit confirmation.

Selecting a profile updates the manager's active selection. Launch actions start the chosen client with that profile's `CODEX_HOME`. When a target is already running under another profile, explain that it must be closed and reopened; provide a user-confirmed graceful restart path only if it can preserve unsaved work. New terminal sessions launched by the manager use the selected profile. Existing terminal sessions retain their old environment.

List removal marks a descriptor as hidden in the existing profile registry; it does not revoke the API helper registration or rewrite the protected key or home. Visible-list saves preserve hidden descriptors. Reconnecting the same home after a successful login check restores its existing identity and kind. Confirmed full deletion forgets its registration after deleting the managed home and protected key. The existing deletion button acts on visible profiles; no archive browser is provided. The activation button remains available for the marked-active profile so it can be reapplied during recovery.

## Implementation choices left to the builder

Choose the smallest maintainable Windows-native GUI and packaging route available on this machine. Confirm how the installed VS Code extension resolves `CODEX_HOME` when VS Code is launched with an overridden environment. Inspect the installed ChatGPT/Codex app and test profile isolation without replacing or deleting the user's current authentication. If desktop-app switching is unsupported, keep the supported CLI/VS Code/terminal behavior and present the desktop-app limitation plainly.

## Initial compatibility and verification (2026-12-04)

- **Codex CLI 0.173.0:** a real `codex exec` using a generated API profile config and command authentication helper completed against a localhost Responses API fixture. The fixture received `/v1/responses` with the expected model and Bearer fixture key; the CLI streamed `LOCAL_PROVIDER_OK` and exited with code 0. The profile registry, DPAPI secret, and Codex home were temporary. No paid provider was contacted. This validates the installed CLI configuration and helper protocol; it does not establish compatibility with every Responses API provider.
- **WinExe helper:** automated tests compile unchanged production sources with a test-only entry point that supplies a temporary composition root to the shared `Program.Run` dispatch. The child returns exactly the fixture key through redirected stdout, with empty stderr, even while the manager GUI mutex is held. The production profile registry is checked for an unchanged SHA256 hash and receives no test fixture entries. The shipped `Main` continues to choose the normal LocalAppData root; it has no test environment override.
- **VS Code extension:** inspection of the installed extension's `out/extension.js` confirms that it resolves `process.env.CODEX_HOME` and passes the environment to its Codex child. Launch tests verify the selected home and removal of inherited authentication overrides. An interactive extension request under a temporary profile has not been verified: the user's VS Code is running and was left open. VS Code must be closed by the user and reopened with the selected environment before validating that path interactively.
- **Desktop app:** discovery found the native CLI executable but no installed ChatGPT/Codex desktop GUI or matching StartApps entry. Desktop switching remains unavailable/unsupported. This manager does not promise to switch ordinary ChatGPT conversations, browser accounts, or desktop chat accounts.
- **Official ChatGPT login:** login is launched through Codex's supported flow with a separate home. Completing browser authorization requires the user; a fresh real browser login was not completed during automated verification.
- **Default home preservation:** verification creates fixture data only under temporary roots and does not modify the existing default home's authentication or configuration. The plan's byte-for-byte comparison of the entire live `.codex` tree cannot establish a stable result while active Codex sessions write logs and session state. Automated preservation checks use controlled fixture homes; no claim is made that all live default-home bytes remained identical during concurrent activity.

## Updated behavior (2026-12-04)

The manager has one Codex screen with profile management, isolated VS Code launch, chat history and an extension host restart action. Opening the editor uses `--new-window`; opening a saved chat can reuse a window. Restart uses a bundled local VS Code extension to execute `workbench.action.restartExtensionHost` in the last focused window with the selected home, then confirms that a replacement host has activated Codex. The generic client section, mode switch, terminal launcher and group restart have been removed. Since 2026-12-05 profiles use a shared `sqlite_home` and the same internal provider identifier with profile-specific credentials/endpoints, so Codex itself lists and resumes the same UUIDs across profiles. Existing databases are imported using SQLite's online backup API and per-thread merges; compatible rollout copies retain canonical filenames and byte offsets. Originals and backups are retained. Login/config homes stay separate. Deleting an account retains session and attachment paths while removing its credentials. It displays account limit snapshots, supports editing saved API profiles and recovering hidden profiles, and saves the chosen theme. Current instructions and verification are in the [README](../../../README.md) and [verification record](../../verification.md).
