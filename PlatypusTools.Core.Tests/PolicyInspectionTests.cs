using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.Core.Services;

namespace PlatypusTools.Core.Tests;

[TestClass]
public sealed class PolicyInspectionTests
{
    [TestMethod]
    public void DecodesAllEmbeddedAppLockerAndWdacPolicies()
    {
        var path = Path.Combine(Path.GetTempPath(), $"policy-test-{Guid.NewGuid():N}.json");
        try
        {
            var payload = new
            {
                omaSettings = new object[]
                {
                    new { value = Convert.ToBase64String(Encoding.UTF8.GetBytes("<RuleCollection Type=\"Exe\" />")) },
                    new { value = "<SiPolicy />" },
                    new { value = "not a policy" }
                }
            };
            File.WriteAllText(path, JsonSerializer.Serialize(payload), Encoding.Unicode);
            var policies = PolicyInspectionService.DecodeApplicationPolicies(path);
            Assert.AreEqual(2, policies.Count);
            Assert.AreEqual("$.omaSettings[0].value", policies[0].Location);
            StringAssert.Contains(policies[1].Xml, "<SiPolicy");
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void RejectsExternalEntitiesInPolicyXml()
    {
        var path = Path.Combine(Path.GetTempPath(), $"policy-test-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(path, "<!DOCTYPE SiPolicy [<!ENTITY x SYSTEM \"file:///C:/test.txt\">]><SiPolicy>&x;</SiPolicy>");
            Assert.ThrowsException<InvalidDataException>(() => PolicyInspectionService.DecodeApplicationPolicies(path));
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    public void FindsApplicationProfilesWithoutMixingUnrelatedJson()
    {
        var root = Path.Combine(Path.GetTempPath(), $"policy-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var policy = Path.Combine(root, "example.AppLocker.JSON");
        var unrelated = Path.Combine(root, "unrelated.json");
        try
        {
            File.WriteAllText(policy, "{}");
            File.WriteAllText(unrelated, "{}");
            var profiles = PolicyInspectionService.FindProfiles(root, true);
            Assert.AreEqual(1, profiles.Count);
            Assert.AreEqual(policy, profiles[0]);
        }
        finally
        {
            File.Delete(policy);
            File.Delete(unrelated);
            Directory.Delete(root);
        }
    }
}
