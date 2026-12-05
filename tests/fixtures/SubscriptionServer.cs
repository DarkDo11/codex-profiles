using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

public static class SubscriptionServer
{
    public static void Main()
    {
        string home = Environment.GetEnvironmentVariable("CODEX_HOME");
        JavaScriptSerializer json = new JavaScriptSerializer();
        Dictionary<string, object> fixture = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(Path.Combine(home, "subscription-fixture.json")));
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            Dictionary<string, object> message = json.Deserialize<Dictionary<string, object>>(line);
            if (!message.ContainsKey("id")) continue;
            string method = (string)message["method"];
            File.AppendAllText(Path.Combine(home, "subscription-requests.jsonl"), line + Environment.NewLine);
            bool fail = (method == "account/read" && fixture.ContainsKey("failAccount")) ||
                (method == "account/rateLimits/read" && fixture.ContainsKey("failLimits"));
            if (fail)
            {
                Console.WriteLine(json.Serialize(new { id = message["id"], error = new { code = -32603, message = "fixture failure" } }));
                continue;
            }
            object result = new { };
            if (method == "account/read") result = new { account = new { type = "chatgpt", planType = fixture["plan"] } };
            if (method == "account/rateLimits/read") result = new
            {
                rateLimits = new
                {
                    planType = fixture["plan"],
                    primary = new { usedPercent = 20, windowDurationMins = 300 },
                    secondary = new { usedPercent = 35, windowDurationMins = 10080 }
                }
            };
            Console.WriteLine(json.Serialize(new { id = message["id"], result = result }));
        }
    }
}
