using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LoreTest.Data;
using LoreTest.Utilities;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Moq.Protected;

namespace LoreTest.Tests
{
    [TestClass]
    public class AzureDevOpsIntegrationTests
    {
        private Mock<HttpMessageHandler> _handlerMock = null!;
        private HttpClient _httpClient = null!;
        private AzureDevOpsIntegrationService _adoService = null!;
        private JiraIntegrationService _jiraService = null!;
        private AppSettings _patSettings = null!;

        [TestInitialize]
        public void Setup()
        {
            _handlerMock = new Mock<HttpMessageHandler>();
            _httpClient = new HttpClient(_handlerMock.Object);
            _adoService = new AzureDevOpsIntegrationService(_httpClient);
            _jiraService = new JiraIntegrationService(_httpClient);
            _patSettings = new AppSettings
            {
                AzureDevOpsEnabled = true,
                AzureDevOpsOrganizationUrl = "https://dev.azure.com/myorg",
                AzureDevOpsDefaultProject = "MyProject",
                AzureDevOpsDefaultWorkItemType = "Bug",
                AzureDevOpsAuthType = AzureDevOpsAuthType.Pat,
                AzureDevOpsPat = "test-pat-token"
            };
        }

        [TestCleanup]
        public void Cleanup()
        {
            _httpClient.Dispose();
        }

        [TestMethod]
        public void ParseReference_HandlesIdsUrlsAndProjects()
        {
            var (p1, id1) = AzureDevOpsIntegrationService.ParseReference("42", _patSettings);
            Assert.AreEqual("MyProject", p1);
            Assert.AreEqual(42, id1);

            var (p2, id2) = AzureDevOpsIntegrationService.ParseReference("#99", _patSettings, "OverrideProj");
            Assert.AreEqual("OverrideProj", p2);
            Assert.AreEqual(99, id2);

            var (p3, id3) = AzureDevOpsIntegrationService.ParseReference("https://dev.azure.com/myorg/OtherProj/_workitems/edit/123", _patSettings);
            Assert.AreEqual("OtherProj", p3);
            Assert.AreEqual(123, id3);

            var (p4, id4) = AzureDevOpsIntegrationService.ParseReference("CustomProj/77", _patSettings);
            Assert.AreEqual("CustomProj", p4);
            Assert.AreEqual(77, id4);

            var (p5, id5) = AzureDevOpsIntegrationService.ParseReference("StandaloneProj", _patSettings);
            Assert.AreEqual("StandaloneProj", p5);
            Assert.IsNull(id5);
        }

        [TestMethod]
        public async Task TestConnectionAsync_WithPat_UsesBasicAuthEmptyUsername()
        {
            string expectedAuth = Convert.ToBase64String(Encoding.UTF8.GetBytes(":test-pat-token"));

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Get &&
                        req.RequestUri!.ToString().Contains("/_apis/projects/MyProject?api-version=7.1") &&
                        req.Headers.Authorization != null &&
                        req.Headers.Authorization.Scheme == "Basic" &&
                        req.Headers.Authorization.Parameter == expectedAuth),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"name\":\"MyProject\"}")
                });

            var (success, message) = await _adoService.TestConnectionAsync(_patSettings);

            Assert.IsTrue(success, message);
        }

        [TestMethod]
        public async Task TestConnectionAsync_WithOAuth_FetchesEntraTokenAndUsesBearer()
        {
            var oauthSettings = new AppSettings
            {
                AzureDevOpsEnabled = true,
                AzureDevOpsOrganizationUrl = "https://dev.azure.com/myorg",
                AzureDevOpsDefaultProject = "MyProject",
                AzureDevOpsAuthType = AzureDevOpsAuthType.OAuth,
                AzureDevOpsTenantId = "tenant-" + Guid.NewGuid().ToString("N"),
                AzureDevOpsClientId = "client-123",
                AzureDevOpsClientSecret = "secret-xyz"
            };

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Post &&
                        req.RequestUri!.ToString().Contains("login.microsoftonline.com")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new { access_token = "mock-oauth-token", expires_in = 3600 }))
                });

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Get &&
                        req.RequestUri!.ToString().Contains("/_apis/projects/MyProject") &&
                        req.Headers.Authorization != null &&
                        req.Headers.Authorization.Scheme == "Bearer" &&
                        req.Headers.Authorization.Parameter == "mock-oauth-token"),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"name\":\"MyProject\"}")
                });

            var (success, message) = await _adoService.TestConnectionAsync(oauthSettings);

            Assert.IsTrue(success, message);
        }

        [TestMethod]
        public async Task FetchWorkItemDetailsAsync_MapsFieldsAndStatus()
        {
            var json = """
            {
              "id": 42,
              "fields": {
                "System.Title": "Checkout fails on Safari",
                "Microsoft.VSTS.TCM.ReproSteps": "<p>Click checkout</p>",
                "System.State": "Active",
                "System.TeamProject": "MyProject",
                "Microsoft.VSTS.Common.Priority": 1,
                "Microsoft.VSTS.Common.Severity": "1 - Critical"
              },
              "_links": {
                "html": { "href": "https://dev.azure.com/myorg/MyProject/_workitems/edit/42" }
              }
            }
            """;

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Get &&
                        req.RequestUri!.ToString().Contains("/MyProject/_apis/wit/workitems/42?api-version=7.1")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });

            var details = await _adoService.FetchWorkItemDetailsAsync("42", _patSettings);

            Assert.IsNotNull(details);
            Assert.AreEqual("42", details.Reference);
            Assert.AreEqual("Checkout fails on Safari", details.Title);
            Assert.AreEqual("<p>Click checkout</p>", details.Description);
            Assert.AreEqual(BugStatus.InProgress, details.Status);
            Assert.AreEqual(BugPriority.High, details.Priority);
            Assert.AreEqual(BugSeverity.Critical, details.Severity);
            Assert.AreEqual("MyProject", details.Project);
        }

        [TestMethod]
        public async Task CreateBugAsync_WithParentId_SendsJsonPatchAndRelation()
        {
            string? capturedBody = null;
            string? capturedContentType = null;

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Post &&
                        req.RequestUri!.ToString().Contains("/MyProject/_apis/wit/workitems/$Bug?api-version=7.1")),
                    ItExpr.IsAny<CancellationToken>())
                .Callback<HttpRequestMessage, CancellationToken>((req, _) =>
                {
                    capturedContentType = req.Content?.Headers.ContentType?.MediaType;
                    capturedBody = req.Content?.ReadAsStringAsync().Result;
                })
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"id\": 105, \"_links\": {\"html\": {\"href\": \"https://dev.azure.com/myorg/MyProject/_workitems/edit/105\"}}}")
                });

            var bug = new Bug
            {
                Title = "Crash on save",
                Description = "Click Save button",
                Priority = BugPriority.High,
                Severity = BugSeverity.Major
            };

            var result = await _adoService.CreateBugAsync(bug, "42", _patSettings);

            Assert.IsTrue(result.Success);
            Assert.AreEqual("105", result.Reference);
            Assert.AreEqual("MyProject", result.Project);
            Assert.AreEqual("application/json-patch+json", capturedContentType);
            Assert.IsNotNull(capturedBody);
            Assert.Contains("/fields/System.Title", capturedBody);
            Assert.Contains("/relations/-", capturedBody);
            Assert.Contains("/workItems/42", capturedBody);
        }

        [TestMethod]
        public async Task UpdateBugAsync_WhenStateRejected_FallsBackGracefullyWithWarning()
        {
            int patchCalls = 0;

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Patch &&
                        req.RequestUri!.ToString().Contains("/MyProject/_apis/wit/workitems/105?api-version=7.1")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
                {
                    patchCalls++;
                    string body = req.Content!.ReadAsStringAsync().Result;
                    if (body.Contains("/fields/System.State"))
                    {
                        return new HttpResponseMessage(HttpStatusCode.BadRequest)
                        {
                            Content = new StringContent("{\"message\":\"Invalid state transition\"}")
                        };
                    }
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"id\": 105}")
                    };
                });

            var bug = new Bug
            {
                Title = "Updated Title",
                Description = "Updated Desc",
                Status = BugStatus.Resolved,
                Priority = BugPriority.Medium,
                Severity = BugSeverity.Minor
            };

            var result = await _adoService.UpdateBugAsync(bug, "105", _patSettings);

            Assert.IsTrue(result.Success);
            Assert.AreEqual(2, patchCalls);
            Assert.IsNotNull(result.Warning);
            Assert.Contains("Status", result.Warning);
        }

        [TestMethod]
        public async Task JiraUpdateBugAsync_UpdatesFieldsAndTransitionsStatus()
        {
            var jiraSettings = new AppSettings
            {
                JiraEnabled = true,
                JiraBaseUrl = "https://test.atlassian.net",
                JiraEmail = "user@test.com",
                JiraApiToken = "token"
            };

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Put &&
                        req.RequestUri!.ToString().Contains("/rest/api/2/issue/KAN-10")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.NoContent));

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Get &&
                        req.RequestUri!.ToString().Contains("/rest/api/2/issue/KAN-10/transitions")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"transitions\":[{\"id\":\"31\",\"name\":\"Done\",\"to\":{\"name\":\"Done\"}}]}")
                });

            _handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Post &&
                        req.RequestUri!.ToString().Contains("/rest/api/2/issue/KAN-10/transitions")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.NoContent));

            var bug = new Bug
            {
                Title = "Fixed bug",
                Description = "Details",
                Status = BugStatus.Closed,
                Priority = BugPriority.High
            };

            var result = await _jiraService.UpdateBugAsync(bug, "KAN-10", jiraSettings);

            Assert.IsTrue(result.Success);
            Assert.AreEqual("KAN-10", result.Reference);
            Assert.IsNull(result.Warning);
        }
    }
}
