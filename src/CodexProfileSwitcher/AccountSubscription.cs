using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace CodexProfileSwitcher
{
    public sealed class AccountSubscription
    {
        public string PlanName { get; internal set; }
        public DateTime? ActiveUntilUtc { get; internal set; }
        public DateTime? CheckedAtUtc { get; internal set; }
        public string Message { get; internal set; }

        internal static AccountSubscription Read(string home, IDictionary<string, object> accountResponse, string limitsPlan)
        {
            AccountSubscription result = new AccountSubscription();
            IDictionary<string, object> account = CodexAppServer.Value(accountResponse, "account") as IDictionary<string, object>;
            if (accountResponse != null && (account == null || CodexAppServer.Value(account, "type") as string != "chatgpt"))
            {
                result.Message = "Войдите в аккаунт ChatGPT, чтобы проверить подписку.";
                return result;
            }
            string plan = CodexAppServer.Value(account, "planType") as string;
            string accountPlan = DisplayPlan(plan);
            result.PlanName = DisplayPlan(limitsPlan) ?? accountPlan;
            if (result.PlanName == "Pro" && accountPlan != null && accountPlan.StartsWith("Pro ", StringComparison.Ordinal))
                result.PlanName = accountPlan;
            if (account != null) result.CheckedAtUtc = DateTime.UtcNow;

            try
            {
                string path = Path.Combine(home, "auth.json");
                if (!File.Exists(path) || new FileInfo(path).Length > 2 * 1024 * 1024) return result;
                JavaScriptSerializer json = new JavaScriptSerializer();
                IDictionary<string, object> auth = json.DeserializeObject(File.ReadAllText(path)) as IDictionary<string, object>;
                IDictionary<string, object> tokens = CodexAppServer.Value(auth, "tokens") as IDictionary<string, object>;
                string idToken = CodexAppServer.Value(tokens, "id_token") as string;
                if (String.IsNullOrEmpty(idToken)) return result;
                IDictionary<string, object> claims = DecodeClaims(idToken);
                IDictionary<string, object> identity = CodexAppServer.Value(claims, "https://api.openai.com/auth") as IDictionary<string, object>;
                if (identity == null) return result;
                string selectedAccount = CodexAppServer.Value(tokens, "account_id") as string;
                string tokenAccount = CodexAppServer.Value(identity, "chatgpt_account_id") as string;
                if (!String.IsNullOrEmpty(selectedAccount) && !String.Equals(selectedAccount, tokenAccount, StringComparison.Ordinal)) return result;
                string tokenPlan = DisplayPlan(CodexAppServer.Value(identity, "chatgpt_plan_type") as string);
                if (result.PlanName == null) result.PlanName = tokenPlan;
                // A date issued for an old plan must not be attached to a newly detected plan.
                if (tokenPlan != null && String.Equals(tokenPlan, result.PlanName, StringComparison.OrdinalIgnoreCase))
                {
                    result.ActiveUntilUtc = ParseDate(CodexAppServer.Value(identity, "chatgpt_subscription_active_until"));
                    if (!result.CheckedAtUtc.HasValue)
                        result.CheckedAtUtc = ParseDate(CodexAppServer.Value(identity, "chatgpt_subscription_last_checked"));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (FormatException) { }
            catch (InvalidOperationException) { }
            return result;
        }

        private static IDictionary<string, object> DecodeClaims(string token)
        {
            string[] parts = token.Split('.');
            if (parts.Length != 3) return null;
            string payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight((payload.Length + 3) / 4 * 4, '=');
            return new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(Convert.FromBase64String(payload))) as IDictionary<string, object>;
        }

        private static DateTime? ParseDate(object value)
        {
            DateTimeOffset date;
            return value is string && DateTimeOffset.TryParse((string)value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out date) ? (DateTime?)date.UtcDateTime : null;
        }

        internal static string DisplayPlan(string plan)
        {
            if (String.IsNullOrWhiteSpace(plan) || plan.Length > 80 || plan.Any(Char.IsControl)) return null;
            string key = plan.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "").Replace(" ", "");
            switch (key)
            {
                case "unknown": return null;
                case "free": return "Free";
                case "go": return "Go";
                case "plus": return "Plus";
                case "pro": return "Pro";
                case "prolite": return "Pro Lite";
                case "promax": return "Pro Max";
                case "proultra": return "Pro Ultra";
                case "team": return "Team";
                case "business":
                case "selfservebusiness": return "Business";
                case "selfservebusinessprolite": return "Business Pro Lite";
                case "enterprise": return "Enterprise";
                case "edu":
                case "education": return "Edu";
                case "edupro": return "Edu Pro";
                default: return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(plan.Trim().Replace('_', ' ').Replace('-', ' '));
            }
        }
    }
}
