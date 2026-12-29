using System.ComponentModel.DataAnnotations;

namespace EventTicketing.Application.DTOs
{
    public class UpdateCommissionRequest
    {
        [Range(typeof(decimal), "10", "50", ErrorMessage = "Commission percent must be between 10 and 50.")]
        public decimal CommissionPercent { get; set; }
    }
}
