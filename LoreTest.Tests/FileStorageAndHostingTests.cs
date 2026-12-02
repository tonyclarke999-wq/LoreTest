using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using LoreTest.Controllers;
using LoreTest.Data;
using LoreTest.Utilities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using Moq.Protected;

namespace LoreTest.Tests
{
    [TestClass]
    public class FileStorageAndHostingTests
    {
        private string _tempDir = null!;

        [TestInitialize]
        public void Setup()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "loretest_storage_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }

        [TestMethod]
        public async Task LocalFileStorage_SaveReadDelete_RoundTripsCorrectly()
        {
            var storage = new LocalFileStorageService(_tempDir);
            byte[] payload = Encoding.UTF8.GetBytes("hello loretest attachment");

            using var input = new MemoryStream(payload);
            string storedPath = await storage.SaveAsync("bugs/10/test.txt", input, "text/plain");

            Assert.AreEqual("bugs/10/test.txt", storedPath);

            var read = await storage.OpenReadAsync(storedPath);
            Assert.IsNotNull(read);
            using (read.Content)
            using (var reader = new StreamReader(read.Content))
            {
                Assert.AreEqual("hello loretest attachment", await reader.ReadToEndAsync());
            }

            await storage.DeleteAsync(storedPath);
            Assert.IsNull(await storage.OpenReadAsync(storedPath));
        }

        [TestMethod]
        public async Task LocalFileStorage_RejectsPathTraversal()
        {
            var storage = new LocalFileStorageService(_tempDir);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes("bad"));

            bool threw = false;
            try
            {
                await storage.SaveAsync("../../evil.txt", input);
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }

            Assert.IsTrue(threw, "Expected path traversal attempt to throw InvalidOperationException.");
        }

        [TestMethod]
        public async Task AzureBlobStorage_SaveReadDelete_SignsAndCallsBlobRestApi()
        {
            var handlerMock = new Mock<HttpMessageHandler>();
            string? capturedAuthScheme = null;
            string? capturedBlobType = null;

            handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Put &&
                        req.RequestUri!.ToString().Contains("/bug-attachments/bugs/5/shot.png")),
                    ItExpr.IsAny<CancellationToken>())
                .Callback<HttpRequestMessage, CancellationToken>((req, _) =>
                {
                    capturedAuthScheme = req.Headers.Authorization?.Scheme;
                    capturedBlobType = req.Headers.TryGetValues("x-ms-blob-type", out var vals) ? vals.FirstOrDefault() : null;
                })
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.Created));

            handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Get &&
                        req.RequestUri!.ToString().Contains("/bug-attachments/bugs/5/shot.png")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("png-bytes"))
                });

            handlerMock.Protected()
                .Setup<Task<HttpResponseMessage>>(
                    "SendAsync",
                    ItExpr.Is<HttpRequestMessage>(req =>
                        req.Method == HttpMethod.Delete &&
                        req.RequestUri!.ToString().Contains("/bug-attachments/bugs/5/shot.png")),
                    ItExpr.IsAny<CancellationToken>())
                .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.Accepted));

            string fakeKey = Convert.ToBase64String(Encoding.UTF8.GetBytes("01234567890123456789012345678901"));
            string connStr = $"DefaultEndpointsProtocol=https;AccountName=loretestacct;AccountKey={fakeKey};EndpointSuffix=core.windows.net";

            using var httpClient = new HttpClient(handlerMock.Object);
            var blobStorage = new AzureBlobStorageService(httpClient, connStr, "bug-attachments");

            using var input = new MemoryStream(Encoding.UTF8.GetBytes("png-bytes"));
            string storedKey = await blobStorage.SaveAsync("bugs/5/shot.png", input, "image/png");

            Assert.AreEqual("bugs/5/shot.png", storedKey);
            Assert.AreEqual("SharedKey", capturedAuthScheme);
            Assert.AreEqual("BlockBlob", capturedBlobType);

            var read = await blobStorage.OpenReadAsync(storedKey);
            Assert.IsNotNull(read);
            using (read.Content)
            using (var reader = new StreamReader(read.Content))
            {
                Assert.AreEqual("png-bytes", await reader.ReadToEndAsync());
            }

            await blobStorage.DeleteAsync(storedKey);
        }

        [TestMethod]
        public async Task AttachmentsController_Download_ReturnsFileFromStorage()
        {
            var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase("AttachmentsTest_" + Guid.NewGuid().ToString("N"))
                .Options;

            var storage = new LocalFileStorageService(_tempDir);
            using var input = new MemoryStream(Encoding.UTF8.GetBytes("log-content"));
            string storedPath = await storage.SaveAsync("bugs/1/error.log", input, "text/plain");

            using var db = new ApplicationDbContext(dbOptions, new Mock<IServiceProvider>().Object);
            var attachment = new BugAttachment
            {
                BugId = 1,
                FileName = "error.log",
                FilePath = storedPath,
                ContentType = "text/plain",
                FileSize = 11
            };
            db.BugAttachments.Add(attachment);
            await db.SaveChangesAsync();

            var controller = new AttachmentsController(db, storage);
            var result = await controller.Download(attachment.Id, CancellationToken.None);

            Assert.IsInstanceOfType(result, typeof(FileStreamResult));
            var fileResult = (FileStreamResult)result;
            Assert.AreEqual("error.log", fileResult.FileDownloadName);
            Assert.AreEqual("text/plain", fileResult.ContentType);
            await fileResult.FileStream.DisposeAsync();
        }

        [TestMethod]
        public void DbContextXmlRepository_StoresAndRetrievesDataProtectionKeys()
        {
            var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase("DataProtectionKeysTest_" + Guid.NewGuid().ToString("N"))
                .Options;

            var spMock = new Mock<IServiceProvider>().Object;
            var factoryMock = new Mock<IDbContextFactory<ApplicationDbContext>>();
            factoryMock.Setup(f => f.CreateDbContext()).Returns(() => new ApplicationDbContext(dbOptions, spMock));

            var repo = new DbContextXmlRepository(factoryMock.Object);
            var keyElement = new XElement("key", new XAttribute("id", "test-key-1"));

            repo.StoreElement(keyElement, "key-test-1");
            var all = repo.GetAllElements();

            Assert.HasCount(1, all);
            Assert.AreEqual("test-key-1", all.First().Attribute("id")?.Value);
        }
    }
}
