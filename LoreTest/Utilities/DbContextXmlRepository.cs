#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using LoreTest.Data;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;

namespace LoreTest.Utilities
{
    /// <summary>
    /// Persists ASP.NET Core Data Protection keys in ApplicationDbContext so cookies and
    /// antiforgery tokens survive container restarts and scale-to-zero across both
    /// PostgreSQL (Standalone) and Azure SQL Server (Azure).
    /// </summary>
    public class DbContextXmlRepository(IDbContextFactory<ApplicationDbContext> dbContextFactory) : IXmlRepository
    {
        public IReadOnlyCollection<XElement> GetAllElements()
        {
            using var db = dbContextFactory.CreateDbContext();
            var elements = new List<XElement>();
            foreach (var key in db.DataProtectionKeys.AsNoTracking().ToList())
            {
                if (!string.IsNullOrWhiteSpace(key.Xml))
                {
                    elements.Add(XElement.Parse(key.Xml));
                }
            }
            return elements.AsReadOnly();
        }

        public void StoreElement(XElement element, string friendlyName)
        {
            ArgumentNullException.ThrowIfNull(element);

            using var db = dbContextFactory.CreateDbContext();
            db.DataProtectionKeys.Add(new DataProtectionKey
            {
                FriendlyName = friendlyName,
                Xml = element.ToString(SaveOptions.DisableFormatting)
            });
            db.SaveChanges();
        }
    }
}
