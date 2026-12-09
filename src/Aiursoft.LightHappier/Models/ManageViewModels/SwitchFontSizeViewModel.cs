using System.ComponentModel.DataAnnotations;

namespace Aiursoft.LightHappier.Models.ManageViewModels;

public class SwitchFontSizeViewModel
{
    [Required(ErrorMessage = "The {0} is required.")]
    [Display(Name = "Font size")]
    public required string FontSize { get; set; }
}
