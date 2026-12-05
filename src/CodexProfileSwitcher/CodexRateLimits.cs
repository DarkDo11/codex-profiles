using System;
using System.Collections.Generic;
using System.IO;

namespace CodexProfileSwitcher
{
    public sealed class RateLimitWindow
    {
        public int UsedPercent { get; internal set; }
        public DateTime? ResetsAtUtc { get; internal set; }
    }

    public sealed class AccountLimits
    {
        public RateLimitWindow FiveHours { get; internal set; }
        public RateLimitWindow SevenDays { get; internal set; }
        public long? AvailableResets { get; internal set; }
        public DateTime? UpdatedAtUtc { get; internal set; }
        public string Message { get; internal set; }
        public AccountSubscription Subscription { get; internal set; }
    }

    public enum RateLimitResetOutcome
    {
        Reset, NothingToReset, NoCredit, Unsupported, Unconfirmed
    }

    public sealed class CodexRateLimits
    {
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly long LastUnixSecond = (DateTime.MaxValue.Ticks - UnixEpoch.Ticks) / TimeSpan.TicksPerSecond;

        public AccountLimits Read(string codexPath, Profile profile)
        {
            return Read(codexPath, profile, false);
        }

        public AccountLimits Read(string codexPath, Profile profile, bool refreshSubscription)
        {
            if (profile == null) throw new ArgumentNullException("profile");
            if (!String.Equals(profile.Kind, "ChatGPT", StringComparison.OrdinalIgnoreCase))
                return new AccountLimits { Message = "Нет данных о лимитах API-провайдера" };
            if (String.IsNullOrWhiteSpace(codexPath))
                return new AccountLimits { Message = "Codex CLI недоступен" };
            if (!Directory.Exists(profile.CodeXHome))
                return new AccountLimits { Message = "Войдите в аккаунт ChatGPT и обновите лимиты" };

            try
            {
                using (CodexAppServer server = new CodexAppServer(codexPath, profile.CodeXHome))
                {
                    IDictionary<string, object> account = null;
                    bool accountFailed = false;
                    try { account = server.Request("account/read", new { refreshToken = refreshSubscription }); }
                    catch { accountFailed = true; }
                    AccountLimits limits;
                    string plan = null;
                    try
                    {
                        IDictionary<string, object> response = server.Request("account/rateLimits/read", null);
                        limits = Parse(response);
                        IDictionary<string, object> snapshot = CodexSnapshot(response);
                        plan = CodexAppServer.Value(snapshot, "planType") as string;
                    }
                    catch (TimeoutException) { limits = new AccountLimits { Message = "Codex не ответил вовремя. Повторите обновление." }; }
                    catch (CodexAppServerException) { limits = new AccountLimits { Message = "Лимиты недоступны. Проверьте вход в ChatGPT и подключение." }; }
                    catch { limits = new AccountLimits { Message = "Не удалось обновить лимиты. Повторите обновление." }; }
                    limits.Subscription = AccountSubscription.Read(profile.CodeXHome, account, plan);
                    if (accountFailed) limits.Subscription.Message = "Не удалось обновить подписку. Повторите проверку.";
                    return limits;
                }
            }
            catch (TimeoutException)
            {
                return new AccountLimits { Message = "Codex не ответил вовремя. Повторите обновление." };
            }
            catch (CodexAppServerException exception)
            {
                if (exception.ErrorCode == -32601)
                    return new AccountLimits { Message = "Установленный Codex CLI не поддерживает чтение лимитов" };
                return new AccountLimits { Message = "Лимиты недоступны. Проверьте вход в ChatGPT и подключение." };
            }
            catch
            {
                return new AccountLimits { Message = "Не удалось обновить лимиты. Проверьте Codex CLI и повторите обновление." };
            }
        }

        internal RateLimitResetOutcome ConsumeReset(string codexPath, Profile profile, Guid requestId)
        {
            if (String.IsNullOrWhiteSpace(codexPath) || profile.Kind != "ChatGPT" || !Directory.Exists(profile.CodeXHome))
                return RateLimitResetOutcome.Unsupported;

            try
            {
                using (CodexAppServer server = new CodexAppServer(codexPath, profile.CodeXHome))
                    return ParseResetOutcome(server.Request("account/rateLimitResetCredit/consume",
                        new { idempotencyKey = requestId.ToString("D") }));
            }
            catch (CodexAppServerException exception)
            {
                return exception.ErrorCode == -32601 ? RateLimitResetOutcome.Unsupported : RateLimitResetOutcome.Unconfirmed;
            }
            catch { return RateLimitResetOutcome.Unconfirmed; }
        }

        internal static RateLimitResetOutcome ParseResetOutcome(IDictionary<string, object> response)
        {
            switch (CodexAppServer.Value(response, "outcome") as string)
            {
                case "reset":
                case "alreadyRedeemed": return RateLimitResetOutcome.Reset;
                case "nothingToReset": return RateLimitResetOutcome.NothingToReset;
                case "noCredit": return RateLimitResetOutcome.NoCredit;
                default: return RateLimitResetOutcome.Unconfirmed;
            }
        }

        internal static AccountLimits Parse(IDictionary<string, object> result)
        {
            IDictionary<string, object> snapshot = CodexSnapshot(result);

            object resetCount = CodexAppServer.Value(Child(result, "rateLimitResetCredits"), "availableCount");
            long? count = resetCount as long? ?? resetCount as int?;
            AccountLimits limits = new AccountLimits { UpdatedAtUtc = DateTime.UtcNow };
            if (count.HasValue && count.Value >= 0) limits.AvailableResets = count.Value;
            ReadWindow(limits, Child(snapshot, "primary"));
            ReadWindow(limits, Child(snapshot, "secondary"));
            if (limits.FiveHours == null && limits.SevenDays == null)
                limits.Message = "Нет данных для периодов 5 часов и 7 дней";
            return limits;
        }

        private static IDictionary<string, object> Child(IDictionary<string, object> parent, string name)
        {
            return CodexAppServer.Value(parent, name) as IDictionary<string, object>;
        }

        private static IDictionary<string, object> CodexSnapshot(IDictionary<string, object> result)
        {
            IDictionary<string, object> snapshot = Child(Child(result, "rateLimitsByLimitId"), "codex");
            if (snapshot != null) return snapshot;
            snapshot = Child(result, "rateLimits");
            string bucketId = CodexAppServer.Value(snapshot, "limitId") as string;
            return String.IsNullOrEmpty(bucketId) || bucketId == "codex" ? snapshot : null;
        }

        private static void ReadWindow(AccountLimits limits, IDictionary<string, object> data)
        {
            int? duration = CodexAppServer.Value(data, "windowDurationMins") as int?;
            if (duration != 300 && duration != 10080) return;
            int? used = CodexAppServer.Value(data, "usedPercent") as int?;
            if (!used.HasValue || used.Value < 0) return;

            object resetValue = CodexAppServer.Value(data, "resetsAt");
            long? resetsAt = resetValue as long? ?? resetValue as int?;
            RateLimitWindow window = new RateLimitWindow { UsedPercent = used.Value };
            if (resetsAt > 0 && resetsAt <= LastUnixSecond)
                window.ResetsAtUtc = UnixEpoch.AddSeconds(resetsAt.Value);
            if (duration == 300) limits.FiveHours = window;
            else limits.SevenDays = window;
        }
    }
}
