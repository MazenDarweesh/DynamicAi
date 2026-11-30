using DynamicAi.Application.Interfaces;
using DynamicAi.Application.Services;
using DynamicAi.Domain.Entities;
using FakeItEasy;
using FluentAssertions;
using Microsoft.Extensions.Logging;

namespace DynamicAI.Tests.Unit.Services;

public class FeedbackServiceOptimizationTests
{
    private readonly ITrainingExampleRepository _trainingRepo = A.Fake<ITrainingExampleRepository>();
    private readonly IQueryLogRepository _queryLogRepo = A.Fake<IQueryLogRepository>();
    private readonly IColumnSynonymRepository _synonymRepo = A.Fake<IColumnSynonymRepository>();
    private readonly IQueryCacheService _queryCacheService = A.Fake<IQueryCacheService>();
    private readonly IConversationContextService _contextService = A.Fake<IConversationContextService>();
    private readonly ILogger<FeedbackService> _logger = A.Fake<ILogger<FeedbackService>>();

    private FeedbackService CreateSut() =>
        new(
            _trainingRepo,
            _queryLogRepo,
            _synonymRepo,
            _queryCacheService,
            _contextService,
            _logger);

    [Fact]
    public async Task RecordPositiveFeedbackAsync_WhenExampleAlreadyExists_SkipsAddAsyncAndUpdatesStatusToLike()
    {
        // Arrange
        var queryLogId = Guid.NewGuid();
        var queryLog = new QueryLog
        {
            Id = queryLogId,
            RawQuestion = "إجمالي المبيعات اليوم",
            GeneratedSql = "SELECT SUM(Total) FROM SalesView",
            SchemaContext = "{\"SalesView\":[\"Total\"]}",
            CompanyId = 7,
            PageId = 244
        };

        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(queryLog);
        A.CallTo(() => _trainingRepo.ExistsByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(true);
        A.CallTo(() => _trainingRepo.GetVerifiedCountAsync(A<CancellationToken>._))
            .Returns(12);

        var sut = CreateSut();

        // Act
        var result = await sut.RecordPositiveFeedbackAsync(queryLogId);

        // Assert
        result.Should().BeTrue();
        A.CallTo(() => _trainingRepo.AddAsync(A<TrainingExample>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        A.CallTo(() => _queryLogRepo.UpdateFeedbackStatusAsync(queryLogId, "Like", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RecordPositiveFeedbackAsync_WhenExampleDoesNotExist_AddsExampleAndUpdatesStatusToLike()
    {
        // Arrange
        var queryLogId = Guid.NewGuid();
        var queryLog = new QueryLog
        {
            Id = queryLogId,
            RawQuestion = "عدد العقود النشطة",
            GeneratedSql = "SELECT COUNT(*) FROM ContractViewWithPaid",
            SchemaContext = "{\"ContractViewWithPaid\":[\"ContractID\"]}",
            CompanyId = 5,
            PageId = 101
        };

        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(queryLog);
        A.CallTo(() => _trainingRepo.GetByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns((TrainingExample?)null);
        A.CallTo(() => _trainingRepo.ExistsByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(false);
        A.CallTo(() => _trainingRepo.GetVerifiedCountAsync(A<CancellationToken>._))
            .Returns(13);

        var sut = CreateSut();

        // Act
        var result = await sut.RecordPositiveFeedbackAsync(queryLogId, tenantId: 9);

        // Assert
        result.Should().BeTrue();
        A.CallTo(() => _trainingRepo.UpdateAsync(A<TrainingExample>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        A.CallTo(() => _trainingRepo.AddAsync(
                A<TrainingExample>.That.Matches(e =>
                    e.OriginalQueryLogId == queryLogId &&
                    e.NaturalQuery == queryLog.RawQuestion &&
                    e.GeneratedSql == queryLog.GeneratedSql &&
                    e.SchemaContext == queryLog.SchemaContext &&
                    e.FeedbackSource == "UserLike" &&
                    e.TenantId == 9 &&
                    e.PageId == 101 &&
                    !e.IsVerified),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _queryLogRepo.UpdateFeedbackStatusAsync(queryLogId, "Like", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RecordPositiveFeedbackAsync_WhenAutoCaptureExampleExists_UpgradesViaUpdateAsyncWithoutAddAsync()
    {
        // Arrange
        var queryLogId = Guid.NewGuid();
        var queryLog = new QueryLog
        {
            Id = queryLogId,
            RawQuestion = "مبيعات الشهر",
            GeneratedSql = "SELECT SUM(Total) FROM SalesView",
            SchemaContext = "{\"SalesView\":[\"Total\"]}",
            CompanyId = 7,
            PageId = 244
        };
        var existing = new TrainingExample
        {
            Id = Guid.NewGuid(),
            OriginalQueryLogId = queryLogId,
            NaturalQuery = queryLog.RawQuestion,
            GeneratedSql = queryLog.GeneratedSql,
            FeedbackSource = "AutoCapture",
            TenantId = null,
            PageId = 244,
            IsVerified = false
        };

        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(queryLog);
        A.CallTo(() => _trainingRepo.GetByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(existing);
        A.CallTo(() => _trainingRepo.GetVerifiedCountAsync(A<CancellationToken>._))
            .Returns(14);

        var sut = CreateSut();

        // Act
        var result = await sut.RecordPositiveFeedbackAsync(queryLogId);

        // Assert
        result.Should().BeTrue();
        A.CallTo(() => _trainingRepo.UpdateAsync(
                A<TrainingExample>.That.Matches(e =>
                    e == existing &&
                    e.FeedbackSource == "UserLike" &&
                    e.TenantId == 7),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _trainingRepo.AddAsync(A<TrainingExample>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        A.CallTo(() => _queryLogRepo.UpdateFeedbackStatusAsync(queryLogId, "Like", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RecordNegativeFeedbackAsync_WhenAutoCaptureExampleExists_UpgradesViaUpdateAsyncWithoutAddAsync()
    {
        // Arrange
        var queryLogId = Guid.NewGuid();
        var queryLog = new QueryLog
        {
            Id = queryLogId,
            RawQuestion = "مبيعات أمس",
            GeneratedSql = "SELECT * FROM SalesView",
            SchemaContext = "{\"SalesView\":[\"Total\"]}",
            CompanyId = 7,
            PageId = 244
        };
        var existing = new TrainingExample
        {
            Id = Guid.NewGuid(),
            OriginalQueryLogId = queryLogId,
            NaturalQuery = queryLog.RawQuestion,
            GeneratedSql = "SELECT * FROM SalesView",
            FeedbackSource = "AutoCapture",
            TenantId = 7,
            PageId = 244,
            IsVerified = true
        };

        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(queryLog);
        A.CallTo(() => _trainingRepo.GetByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(existing);

        var sut = CreateSut();

        // Act
        var result = await sut.RecordNegativeFeedbackAsync(
            queryLogId,
            wrongSql: "SELECT Total FROM SalesView WHERE BadFilter = 1",
            userComment: "Wrong filter applied");

        // Assert
        result.Should().BeTrue();
        A.CallTo(() => _trainingRepo.UpdateAsync(
                A<TrainingExample>.That.Matches(e =>
                    e == existing &&
                    e.FeedbackSource == "UserDislike" &&
                    e.CorrectionNotes == "Wrong filter applied" &&
                    e.GeneratedSql == "SELECT Total FROM SalesView WHERE BadFilter = 1" &&
                    !e.IsVerified),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _trainingRepo.AddAsync(A<TrainingExample>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        A.CallTo(() => _queryLogRepo.UpdateFeedbackStatusAsync(queryLogId, "Dislike", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RecordNegativeFeedbackAsync_WhenExampleDoesNotExist_AddsExampleAndUpdatesStatusToDislike()
    {
        // Arrange
        var queryLogId = Guid.NewGuid();
        var queryLog = new QueryLog
        {
            Id = queryLogId,
            RawQuestion = "إجمالي المصروفات",
            GeneratedSql = "SELECT SUM(Amount) FROM ExpensesView",
            SchemaContext = "{\"ExpensesView\":[\"Amount\"]}",
            ErrorMessage = "Incorrect table",
            CompanyId = 5,
            PageId = 101
        };

        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(queryLog);
        A.CallTo(() => _trainingRepo.GetByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns((TrainingExample?)null);

        var sut = CreateSut();

        // Act
        var result = await sut.RecordNegativeFeedbackAsync(queryLogId, tenantId: 9);

        // Assert
        result.Should().BeTrue();
        A.CallTo(() => _trainingRepo.UpdateAsync(A<TrainingExample>._, A<CancellationToken>._))
            .MustNotHaveHappened();
        A.CallTo(() => _trainingRepo.AddAsync(
                A<TrainingExample>.That.Matches(e =>
                    e.OriginalQueryLogId == queryLogId &&
                    e.NaturalQuery == queryLog.RawQuestion &&
                    e.GeneratedSql == queryLog.GeneratedSql &&
                    e.SchemaContext == queryLog.SchemaContext &&
                    e.ErrorMessage == queryLog.ErrorMessage &&
                    e.CorrectionNotes == "User disliked - needs manual SQL correction" &&
                    e.FeedbackSource == "UserDislike" &&
                    e.TenantId == 9 &&
                    e.PageId == 101 &&
                    !e.IsVerified),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _queryLogRepo.UpdateFeedbackStatusAsync(queryLogId, "Dislike", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RecordPositiveFeedbackAsync_WhenQueryLogInitiallyNull_RetriesOnceAndSucceeds()
    {
        // Arrange
        var queryLogId = Guid.NewGuid();
        var queryLog = new QueryLog
        {
            Id = queryLogId,
            RawQuestion = "إجمالي المبيعات اليوم",
            GeneratedSql = "SELECT SUM(Total) FROM SalesView",
            SchemaContext = "{\"SalesView\":[\"Total\"]}",
            CompanyId = 7,
            PageId = 244
        };

        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .ReturnsNextFromSequence((QueryLog?)null, queryLog);
        A.CallTo(() => _trainingRepo.GetByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns((TrainingExample?)null);
        A.CallTo(() => _trainingRepo.ExistsByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns(false);
        A.CallTo(() => _trainingRepo.GetVerifiedCountAsync(A<CancellationToken>._))
            .Returns(15);

        var sut = CreateSut();

        // Act
        var result = await sut.RecordPositiveFeedbackAsync(queryLogId);

        // Assert
        result.Should().BeTrue();
        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .MustHaveHappened(2, Times.Exactly);
        A.CallTo(() => _trainingRepo.AddAsync(
                A<TrainingExample>.That.Matches(e =>
                    e.OriginalQueryLogId == queryLogId &&
                    e.FeedbackSource == "UserLike"),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _queryLogRepo.UpdateFeedbackStatusAsync(queryLogId, "Like", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RecordNegativeFeedbackAsync_WhenQueryLogInitiallyNull_RetriesOnceAndSucceeds()
    {
        // Arrange
        var queryLogId = Guid.NewGuid();
        var queryLog = new QueryLog
        {
            Id = queryLogId,
            RawQuestion = "إجمالي المصروفات",
            GeneratedSql = "SELECT SUM(Amount) FROM ExpensesView",
            SchemaContext = "{\"ExpensesView\":[\"Amount\"]}",
            CompanyId = 5,
            PageId = 101
        };

        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .ReturnsNextFromSequence((QueryLog?)null, queryLog);
        A.CallTo(() => _trainingRepo.GetByQueryLogIdAsync(queryLogId, A<CancellationToken>._))
            .Returns((TrainingExample?)null);

        var sut = CreateSut();

        // Act
        var result = await sut.RecordNegativeFeedbackAsync(queryLogId, tenantId: 9);

        // Assert
        result.Should().BeTrue();
        A.CallTo(() => _queryLogRepo.GetByIdAsync(queryLogId, A<CancellationToken>._))
            .MustHaveHappened(2, Times.Exactly);
        A.CallTo(() => _trainingRepo.AddAsync(
                A<TrainingExample>.That.Matches(e =>
                    e.OriginalQueryLogId == queryLogId &&
                    e.FeedbackSource == "UserDislike" &&
                    e.TenantId == 9),
                A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
        A.CallTo(() => _queryLogRepo.UpdateFeedbackStatusAsync(queryLogId, "Dislike", A<CancellationToken>._))
            .MustHaveHappenedOnceExactly();
    }
}
