#nullable enable
using System.ComponentModel.DataAnnotations;

namespace LoreTest.Data
{
    public class DataProtectionKey
    {
        [Key]
        public int Id { get; set; }

        [StringLength(500)]
        public string? FriendlyName { get; set; }

        public string? Xml { get; set; }
    }
}
