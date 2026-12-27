using System;

namespace EventTicketing.Domain.Entities
{
    public class AdminAuditLog
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public Guid ActorUserId { get; set; }
        public Guid? TargetUserId { get; set; }
        public string Action { get; set; } = null!;
        public string? Details { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }
}
