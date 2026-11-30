using System;
using LexBrowser.Core;
using LexBrowser.Core.Engine;
using Xunit;

namespace LexBrowser.Tests;

public class ServiceWorkerRecoveryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildEngineFlags_DisablesServiceWorkerStaticRouter(bool enableSmartScreen)
    {
        var settings = new BrowserSettings
        {
            EnableSmartScreen = enableSmartScreen
        };

        string flags = BrowserEngine.BuildEngineFlags(settings);

        Assert.Contains("ServiceWorkerStaticRouter", flags, StringComparison.Ordinal);
        Assert.Contains("DocumentPictureInPictureAPI", flags, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://mail.google.com/mail/u/0/#inbox", "https://mail.google.com/mail/sw.js", true)]
    [InlineData("https://mail.google.com/mail/u/0/", "https://mail.google.com:443/mail/u/0/", true)]
    [InlineData("https://mail.google.com/mail/u/0/", "https://accounts.google.com/sw.js", false)]
    [InlineData("https://mail.google.com/mail/u/0/", "http://mail.google.com/mail/sw.js", false)]
    [InlineData("https://mail.google.com/mail/u/0/", "", false)]
    public void HasSameOrigin_ValidatesSchemeHostAndPort(string navUrl, string candidateUrl, bool expected)
    {
        var navUri = new Uri(navUrl);
        Assert.Equal(expected, ServiceWorkerRecoveryState.HasSameOrigin(navUri, candidateUrl));
    }

    [Fact]
    public void FindStuckWorkersForUri_DetectsOnlyActiveStartingSameOriginWorkers()
    {
        var state = new ServiceWorkerRecoveryState();

        state.ApplyRegistrationsJson("""
        {
          "registrations": [
            { "registrationId": "reg-gmail-0", "scopeURL": "https://mail.google.com/mail/u/0/", "isDeleted": false },
            { "registrationId": "reg-gmail-del", "scopeURL": "https://mail.google.com/mail/u/1/", "isDeleted": true },
            { "registrationId": "reg-other", "scopeURL": "https://docs.google.com/", "isDeleted": false }
          ]
        }
        """);

        state.ApplyVersionsJson("""
        {
          "versions": [
            {
              "versionId": "ver-stuck",
              "registrationId": "reg-gmail-0",
              "scriptURL": "https://mail.google.com/mail/sw.js",
              "runningStatus": "starting",
              "status": "activated"
            },
            {
              "versionId": "ver-running",
              "registrationId": "reg-gmail-0",
              "scriptURL": "https://mail.google.com/mail/sw-ok.js",
              "runningStatus": "running",
              "status": "activated"
            },
            {
              "versionId": "ver-redundant",
              "registrationId": "reg-gmail-0",
              "scriptURL": "https://mail.google.com/mail/sw-old.js",
              "runningStatus": "starting",
              "status": "redundant"
            },
            {
              "versionId": "ver-deleted-reg",
              "registrationId": "reg-gmail-del",
              "scriptURL": "https://mail.google.com/mail/u/1/sw.js",
              "runningStatus": "starting",
              "status": "activated"
            },
            {
              "versionId": "ver-docs",
              "registrationId": "reg-other",
              "scriptURL": "https://docs.google.com/sw.js",
              "runningStatus": "starting",
              "status": "activated"
            }
          ]
        }
        """);

        var gmailUri = new Uri("https://mail.google.com/mail/u/0/#inbox");
        var stuck = state.FindStuckWorkersForUri(gmailUri);

        var target = Assert.Single(stuck);
        Assert.Equal("ver-stuck", target.VersionId);
        Assert.Equal("https://mail.google.com/mail/u/0/", target.ScopeUrl);

        var scopes = state.FindScopeUrlsForUri(gmailUri);
        Assert.Equal(new[] { "https://mail.google.com/mail/u/0/" }, scopes);
    }

    [Fact]
    public void TryReserveReloadForOrigin_EnforcesCooldownPerOrigin()
    {
        var state = new ServiceWorkerRecoveryState();
        var gmail = new Uri("https://mail.google.com/mail/u/0/#inbox");
        var gmailOtherPath = new Uri("https://mail.google.com/mail/u/0/#sent");
        var docs = new Uri("https://docs.google.com/");

        DateTime t0 = new(2026, 11, 29, 18, 0, 0, DateTimeKind.Utc);
        TimeSpan cooldown = TimeSpan.FromSeconds(60);

        Assert.True(state.TryReserveReloadForOrigin(gmail, t0, cooldown));
        Assert.False(state.TryReserveReloadForOrigin(gmailOtherPath, t0.AddSeconds(10), cooldown));
        Assert.True(state.TryReserveReloadForOrigin(docs, t0.AddSeconds(10), cooldown));
        Assert.True(state.TryReserveReloadForOrigin(gmail, t0.AddSeconds(61), cooldown));
    }
}
