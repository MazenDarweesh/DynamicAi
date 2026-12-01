using DynamicAi.Application.Services.Handlers;
using FluentAssertions;
using Xunit;

namespace DynamicAI.Tests.Unit.Services;

public class FollowUpDetectorFragilityTests
{
    [Theory]
    [InlineData("هات فواتير الشهر السابق")]
    [InlineData("مبيعات السنة السابقة للشركة")]
    [InlineData("هات فواتير الشهر ده")]
    [InlineData("مبيعات السنة دي")]
    [InlineData("هات الموردين اللي اشترينا منهم الشهر ده")]
    [InlineData("هات الموردين اللي اشترينا منهم الشهر اللي فات")]
    [InlineData("هات فواتير الشهر قبل السابق")]
    public void IsLikelyFollowUp_PeriodQualifierSabiq_IsStandalone(string question)
        => FollowUpQuestionDetector.IsLikelyFollowUp(question).Should().BeFalse();

    [Theory]
    [InlineData("هات منهم اللي فوق 50000")]
    [InlineData("رتبهم من الأكبر للأصغر")]
    [InlineData("هات منهم أكبر 3 فواتير")]
    [InlineData("اعرض العميل ده")]
    [InlineData("هات منها التفاصيل")]
    public void IsLikelyFollowUp_PronounMarkers_AreFollowUp(string question)
        => FollowUpQuestionDetector.IsLikelyFollowUp(question).Should().BeTrue();
}
