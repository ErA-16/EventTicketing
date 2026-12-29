using System;

namespace EventTicketing.Domain.Entities
{
    public class PlatformSettings
    {
        public const int SingletonId = 1;

        public int Id { get; set; } = SingletonId;
        public decimal CommissionPercent { get; set; } = 10m;
        public DateTime? UpdatedAt { get; set; }
        public Guid? UpdatedByUserId { get; set; }
    }
}
