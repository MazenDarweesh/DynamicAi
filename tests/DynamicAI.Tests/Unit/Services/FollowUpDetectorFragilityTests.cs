using DynamicAi.Application.Services.Handlers;
using FluentAssertions;
using Xunit;

namespace DynamicAI.Tests.Unit.Services;

public class FollowUpDetectorFragilityTests
{
    [Theory]
    [InlineData("هات فواتير الشهر السابق")]
    [InlineData("مبيعات السنة السابقة للشركة")]
    public void IsLikelyFollowUp_PeriodQualifierSabiq_IsStandalone(string question)
        => FollowUpQuestionDetector.IsLikelyFollowUp(question).Should().BeFalse();

    [Theory]
    [InlineData("هات منهم اللي فوق 50000")]
    [InlineData("رتبهم من الأكبر للأصغر")]
    public void IsLikelyFollowUp_PronounMarkers_AreFollowUp(string question)
        => FollowUpQuestionDetector.IsLikelyFollowUp(question).Should().BeTrue();
}
