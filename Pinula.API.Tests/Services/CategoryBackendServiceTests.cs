using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Pinula.API.Context;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using SkiaSharp;

namespace Pinula.API.Tests.Services;

public class CategoryBackendServiceTests : IDisposable
{
    private const string BaseUrl = "https://pinula.app/images/categories/";

    // Valid 1x1 GIF: a real image, but not one of the allowed formats.
    private const string OnePixelGifBase64 = "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7";

    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly CategoryBackendService _service;
    private readonly string _tempFolderPath;
    private readonly string _categoryImagesPath;

    public CategoryBackendServiceTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();

        _tempFolderPath = Path.Combine(Path.GetTempPath(), "PinulaTestUploads_" + Guid.NewGuid());
        _categoryImagesPath = Path.Combine(_tempFolderPath, "images", "categories");
        Directory.CreateDirectory(_categoryImagesPath);

        var envMock = new Mock<IWebHostEnvironment>();
        envMock.Setup(e => e.WebRootPath).Returns(_tempFolderPath);

        var imageService = new ImageProcessingService(
            envMock.Object,
            new Mock<ILogger<ImageProcessingService>>().Object);

        _service = new CategoryBackendService(
            _db,
            new Mock<ILogger<CategoryBackendService>>().Object,
            imageService);
    }

    public void Dispose()
    {
        _db.Dispose();
        if (Directory.Exists(_tempFolderPath))
        {
            Directory.Delete(_tempFolderPath, recursive: true);
        }

        _connection.Close();
        _connection.Dispose();
    }

    #region Helpers

    private static IFormFile CreateFormFile(byte[] content, string fileName, long? reportedLength = null)
    {
        var stream = new MemoryStream(content);
        return new FormFile(stream, 0, reportedLength ?? content.Length, "image", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/octet-stream"
        };
    }

    private static byte[] CreatePng(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static CategoryCreateDto CreateDto(string englishName = "Test", Guid? parentId = null) => new()
    {
        Names = new Dictionary<string, string> { { "en", englishName }, { "cs", englishName } },
        SortOrder = 1,
        ParentCategory = parentId
    };

    private async Task<Category> SeedCategory(
        string englishName,
        short sortOrder = 1,
        Guid? parentId = null,
        string pictureUrl = ImageConstants.DefaultCategory)
    {
        var category = new Category
        {
            Id = Guid.NewGuid(),
            ParentCategoryId = parentId,
            SortOrder = sortOrder,
            PictureUrl = pictureUrl,
            Names = new Dictionary<string, string> { { "en", englishName } }
        };

        _db.Categories.Add(category);
        await _db.SaveChangesAsync();
        return category;
    }

    private async Task LinkRecipeToCategory(Category category)
    {
        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "cook@test.cz",
            Name = "Test",
            Surname = "Cook",
            Role = Roles.User,
            PasswordHash = "hash"
        };

        var unit = new Unit
        {
            Id = Guid.NewGuid(),
            Code = "portion",
            Names = new Dictionary<string, string> { { "en", "portion" } },
            IsServingUnit = true
        };

        var recipe = new Recipe
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            ServingUnitId = unit.Id,
            PhotoUrl = ImageConstants.DefaultRecipe,
            Titles = new Dictionary<string, string> { { "en", "Pancakes" } },
            Categories = { category }
        };

        _db.AddRange(user, unit, recipe);
        await _db.SaveChangesAsync();
    }

    private static void ShouldFail(GeneralResponse result, int statusCode, string errorCode)
    {
        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(statusCode);
        result.ErrorCode.Should().Be(errorCode);
    }

    #endregion

    #region GetCategoriesTree
    [Fact]
    public async Task GetCategoriesTree_ShouldBuildNestedTreeAndLocalizeNamesCorrectly()
    {
        var parentCatId = Guid.NewGuid();
        var childCatId = Guid.NewGuid();

        var parentCategory = new Category
        {
            Id = parentCatId,
            ParentCategoryId = null,
            SortOrder = 1,
            PictureUrl = "main.png",
            Names = new Dictionary<string, string> { { "cs", "Chody" }, { "en", "Courses" } }
        };

        var childCategory = new Category
        {
            Id = childCatId,
            ParentCategoryId = parentCatId,
            SortOrder = 1,
            PictureUrl = "desserts.png",
            Names = new Dictionary<string, string> { { "cs", "Dezerty" }, { "en", "Desserts" } }
        };

        _db.Categories.AddRange(parentCategory, childCategory);
        await _db.SaveChangesAsync();

        var result = await _service.GetCategoriesTree(BaseUrl, "cs");

        result.Should().HaveCount(1, "only one category is a root category");

        var root = result.First();
        root.Id.Should().Be(parentCatId);
        root.Name.Should().Be("Chody", "with lang=cs the czech name should be used");
        root.PictureUrl.Should().Be("https://pinula.app/images/categories/main.png");

        root.ChildCategories.Should().HaveCount(1, "root category should have 1 child category");
        var child = root.ChildCategories.First();
        child.Id.Should().Be(childCatId);
        child.Name.Should().Be("Dezerty");
        child.PictureUrl.Should().Be("https://pinula.app/images/categories/desserts.png");
    }

    [Theory]
    [InlineData("es")]
    [InlineData("cs")]
    public async Task GetCategoriesTree_ShouldFallbackToEnglish_WhenRequestedLanguageIsNotAvailableOrEmpty(string requestedLang)
    {
        _db.Categories.Add(new Category
        {
            Id = Guid.NewGuid(),
            SortOrder = 1,
            PictureUrl = "",
            Names = new Dictionary<string, string> { { "cs", "" }, { "en", "Breakfast" } }
        });
        await _db.SaveChangesAsync();

        var result = await _service.GetCategoriesTree(BaseUrl, requestedLang);

        result.Should().HaveCount(1);
        result.First().Name.Should().Be("Breakfast",
            "language should fall back to english if the requested language is not available or empty");
        result.First().PictureUrl.Should().EndWith(ImageConstants.DefaultCategory,
            "an empty picture should fall back to the default image");
    }

    [Fact]
    public async Task GetCategoriesTree_ShouldOrderRootCategoriesBySortOrder()
    {
        await SeedCategory("Second", sortOrder: 2);
        await SeedCategory("First", sortOrder: 1);

        var result = await _service.GetCategoriesTree(BaseUrl, "en");

        result.Select(c => c.Name).Should().ContainInOrder("First", "Second");
    }

    #endregion

    #region GetCategoryWithChildren

    [Fact]
    public async Task GetCategoryWithChildren_ShouldReturnNull_WhenCategoryDoesNotExist()
    {
        var result = await _service.GetCategoryWithChildren(BaseUrl, "cs", Guid.NewGuid());

        result.Should().BeNull("there is no category with this id");
    }

    [Fact]
    public async Task GetCategoryWithChildren_ShouldReturnCategoryWithSortedChildrenAndCorrectLocalization()
    {
        var parentId = Guid.NewGuid();

        var parentCategory = new Category
        {
            Id = parentId,
            ParentCategoryId = null,
            SortOrder = 1,
            PictureUrl = "parent.png",
            Names = new Dictionary<string, string> { { "cs", "Hlavní jídla" }, { "en", "Main Courses" } }
        };

        var child2 = new Category
        {
            Id = Guid.NewGuid(),
            ParentCategoryId = parentId,
            SortOrder = 2,
            PictureUrl = "child2.png",
            Names = new Dictionary<string, string> { { "cs", "Omáčky" }, { "en", "Sauces" } }
        };

        var child1 = new Category
        {
            Id = Guid.NewGuid(),
            ParentCategoryId = parentId,
            SortOrder = 1,
            PictureUrl = "child1.png",
            Names = new Dictionary<string, string> { { "cs", "Polévky" }, { "en", "Soups" } }
        };

        _db.Categories.AddRange(parentCategory, child2, child1);
        await _db.SaveChangesAsync();

        var result = await _service.GetCategoryWithChildren(BaseUrl, "en", parentId);

        result.Should().NotBeNull();
        result!.Id.Should().Be(parentId);
        result.Name.Should().Be("Main Courses");
        result.PictureUrl.Should().Be("https://pinula.app/images/categories/parent.png");

        result.ChildCategories.Should().HaveCount(2);
        result.ChildCategories.ElementAt(0).Name.Should().Be("Soups", "the category with the lowest sort order should be first");
        result.ChildCategories.ElementAt(1).Name.Should().Be("Sauces");
        result.ChildCategories.ElementAt(0).ChildCategories.Should().BeEmpty("subcategories do not load their own subcategories");
    }

    [Theory]
    [InlineData("es")]
    [InlineData("cs")]
    public async Task GetCategoryWithChildren_ShouldFallbackToEnglish_WhenRequestedLanguageIsNotAvailableOrEmpty(string requestedLang)
    {
        var categoryId = Guid.NewGuid();
        _db.Categories.Add(new Category
        {
            Id = categoryId,
            SortOrder = 1,
            PictureUrl = "",
            Names = new Dictionary<string, string> { { "cs", "" }, { "en", "Desserts" } }
        });
        await _db.SaveChangesAsync();

        var result = await _service.GetCategoryWithChildren(BaseUrl, requestedLang, categoryId);

        result.Should().NotBeNull();
        result!.Name.Should().Be("Desserts",
            "language should fall back to english if the requested language is not available or empty");
        result.PictureUrl.Should().EndWith(ImageConstants.DefaultCategory,
            "an empty picture should fall back to the default image");
    }

    #endregion

    #region GetAllAdminCategoriesFlattened

    [Fact]
    public async Task GetAllAdminCategoriesFlattened_ShouldListChildrenDirectlyAfterParentWithLevel()
    {
        var secondRoot = await SeedCategory("Drinks", sortOrder: 2);
        var firstRoot = await SeedCategory("Meals", sortOrder: 1);
        var child = await SeedCategory("Soups", sortOrder: 1, parentId: firstRoot.Id);

        var result = await _service.GetAllAdminCategoriesFlattened(BaseUrl);

        result.Select(c => c.Id).Should().Equal(firstRoot.Id, child.Id, secondRoot.Id);
        result.Select(c => c.Level).Should().Equal(0, 1, 0);
    }

    [Fact]
    public async Task GetAllAdminCategoriesFlattened_ShouldBuildFullPictureUrl()
    {
        await SeedCategory("Meals", pictureUrl: "meals.webp");

        var result = await _service.GetAllAdminCategoriesFlattened(BaseUrl);

        result.Single().PictureUrl.Should().Be("https://pinula.app/images/categories/meals.webp");
    }

    #endregion

    #region CreateCategory

    [Fact]
    public async Task CreateCategory_ShouldCreateCategoryWithDefaultImage_WhenImageFileIsNull()
    {
        var createDto = new CategoryCreateDto
        {
            Names = new Dictionary<string, string> { { "cs", "Káva" }, { "en", "Coffee" } },
            SortOrder = 5,
            ParentCategory = null
        };

        var result = await _service.CreateCategory(createDto, imageFile: null);

        result.Successful.Should().BeTrue();
        result.StatusCode.Should().Be(201);
        result.Id.Should().NotBeNull();

        var savedCategory = await _db.Categories.FindAsync(result.Id);
        savedCategory.Should().NotBeNull();
        savedCategory!.Names["en"].Should().Be("Coffee");
        savedCategory.SortOrder.Should().Be(5);
        savedCategory.PictureUrl.Should().Be(ImageConstants.DefaultCategory, "the default image is used when none is provided");
    }

    [Theory]
    [InlineData(" ", "Káva")]
    [InlineData("Coffee", null)]
    public async Task CreateCategory_ShouldReturnInvalidData_WhenNameIsMissing(string? nameEn, string? nameCs)
    {
        var names = new Dictionary<string, string>();
        if (nameEn != null) names["en"] = nameEn;
        if (nameCs != null) names["cs"] = nameCs;

        var result = await _service.CreateCategory(new CategoryCreateDto { Names = names }, imageFile: null);

        ShouldFail(result, 400, ApiErrors.Category.InvalidData);
        (await _db.Categories.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateCategory_ShouldTrimNames()
    {
        var dto = new CategoryCreateDto { Names = new Dictionary<string, string> { { "en", " Coffee " }, { "cs", " Káva " } } };

        var result = await _service.CreateCategory(dto, imageFile: null);

        var savedCategory = await _db.Categories.FindAsync(result.Id);
        savedCategory!.Names.Should().BeEquivalentTo(new Dictionary<string, string> { { "en", "Coffee" }, { "cs", "Káva" } });
    }

    [Fact]
    public async Task CreateCategory_ShouldSaveImageAsWebpResizedToMaxWidth_WhenValidImageIsProvided()
    {
        var file = CreateFormFile(CreatePng(1600, 400), "dessert.png");

        var result = await _service.CreateCategory(CreateDto("Desserts"), file);

        result.StatusCode.Should().Be(201);

        var savedCategory = await _db.Categories.FindAsync(result.Id);
        savedCategory!.PictureUrl.Should().EndWith(".webp", "images are converted to webp");

        var savedFilePath = Path.Combine(_categoryImagesPath, savedCategory.PictureUrl);
        File.Exists(savedFilePath).Should().BeTrue("the image file should be written to disk");

        using var savedImage = SKBitmap.Decode(savedFilePath);
        savedImage.Width.Should().Be(800, "category images are resized to a maximum width of 800 px");
        savedImage.Height.Should().Be(200, "the aspect ratio is preserved");
    }

    [Fact]
    public async Task CreateCategory_ShouldNotUpscaleImage_WhenImageIsSmallerThanMaxWidth()
    {
        var file = CreateFormFile(CreatePng(100, 50), "small.png");

        var result = await _service.CreateCategory(CreateDto(), file);

        var savedCategory = await _db.Categories.FindAsync(result.Id);
        using var savedImage = SKBitmap.Decode(Path.Combine(_categoryImagesPath, savedCategory!.PictureUrl));
        savedImage.Width.Should().Be(100);
        savedImage.Height.Should().Be(50);
    }

    [Fact]
    public async Task CreateCategory_ShouldSaveParent_WhenParentCategoryExists()
    {
        var parent = await SeedCategory("Meals");

        var result = await _service.CreateCategory(CreateDto("Soups", parent.Id), imageFile: null);

        result.StatusCode.Should().Be(201);
        var savedCategory = await _db.Categories.FindAsync(result.Id);
        savedCategory!.ParentCategoryId.Should().Be(parent.Id);
    }

    [Fact]
    public async Task CreateCategory_ShouldReturnParentNotFoundAndNotSaveImage_WhenParentCategoryDoesNotExist()
    {
        var file = CreateFormFile(CreatePng(10, 10), "image.png");

        var result = await _service.CreateCategory(CreateDto(parentId: Guid.NewGuid()), file);

        ShouldFail(result, 404, ApiErrors.Category.ParentNotFound);
        (await _db.Categories.CountAsync()).Should().Be(0);
        Directory.EnumerateFiles(_categoryImagesPath).Should().BeEmpty("the image must not be saved when the category is rejected");
    }

    [Theory]
    [InlineData("script.exe", "MZ\u0090\u0000")]        // start of a Windows executable
    [InlineData("document.pdf", "%PDF-1.4")]
    [InlineData("archive.zip", "PK\u0003\u0004")]
    [InlineData("fake.png", "This is not an image")]    // image extension, non-image content
    public async Task CreateCategory_ShouldReturn400_WhenFileContentIsNotAnImage(string fileName, string content)
    {
        var file = CreateFormFile(Encoding.Latin1.GetBytes(content), fileName);

        var result = await _service.CreateCategory(CreateDto(), file);

        ShouldFail(result, 400, ApiErrors.Image.Invalid);
        (await _db.Categories.CountAsync()).Should().Be(0, "the category must not be saved when the image is invalid");
    }

    [Fact]
    public async Task CreateCategory_ShouldReturn415_WhenImageFormatIsNotAllowed()
    {
        var file = CreateFormFile(Convert.FromBase64String(OnePixelGifBase64), "image.gif");

        var result = await _service.CreateCategory(CreateDto(), file);

        ShouldFail(result, 415, ApiErrors.Image.UnsupportedFormat);
        (await _db.Categories.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateCategory_ShouldReturn413_WhenFileIsTooLarge()
    {
        var file = CreateFormFile(CreatePng(10, 10), "huge.png",
            reportedLength: ImageUploadLimits.MaxFileSizeBytes + 1);

        var result = await _service.CreateCategory(CreateDto(), file);

        ShouldFail(result, 413, ApiErrors.Image.TooLarge);
        (await _db.Categories.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateCategory_ShouldReturn400_WhenImageDimensionsAreTooLarge()
    {
        var file = CreateFormFile(CreatePng(10_001, 1), "wide.png");

        var result = await _service.CreateCategory(CreateDto(), file);

        ShouldFail(result, 400, ApiErrors.Image.Invalid);
        (await _db.Categories.CountAsync()).Should().Be(0);
    }

    #endregion

    #region DeleteCategory

    [Fact]
    public async Task DeleteCategory_ShouldReturnNotFound_WhenCategoryDoesNotExist()
    {
        var result = await _service.DeleteCategory(Guid.NewGuid());

        ShouldFail(result, 404, ApiErrors.Category.NotFound);
    }

    [Fact]
    public async Task DeleteCategory_ShouldReturnHasSubcategories_WhenCategoryHasSubcategories()
    {
        var parent = await SeedCategory("Meals");
        await SeedCategory("Soups", parentId: parent.Id);

        var result = await _service.DeleteCategory(parent.Id);

        ShouldFail(result, 409, ApiErrors.Category.HasSubcategories);
        (await _db.Categories.CountAsync()).Should().Be(2, "nothing should be deleted");
    }

    [Fact]
    public async Task DeleteCategory_ShouldReturnInUse_WhenCategoryIsLinkedToRecipe()
    {
        var category = await SeedCategory("Breakfast");
        await LinkRecipeToCategory(category);

        var result = await _service.DeleteCategory(category.Id);

        ShouldFail(result, 409, ApiErrors.Category.InUse);
        (await _db.Categories.AnyAsync(c => c.Id == category.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task DeleteCategory_ShouldDeleteCategoryAndItsImage()
    {
        const string fileName = "breakfast.webp";
        var imagePath = Path.Combine(_categoryImagesPath, fileName);
        await File.WriteAllBytesAsync(imagePath, [1, 2, 3]);
        var category = await SeedCategory("Breakfast", pictureUrl: fileName);

        var result = await _service.DeleteCategory(category.Id);

        result.StatusCode.Should().Be(200);
        result.Successful.Should().BeTrue();
        (await _db.Categories.AnyAsync(c => c.Id == category.Id)).Should().BeFalse();
        File.Exists(imagePath).Should().BeFalse("the category image should be removed from disk");
    }

    [Fact]
    public async Task DeleteCategory_ShouldKeepDefaultImage()
    {
        var defaultImagePath = Path.Combine(_categoryImagesPath, ImageConstants.DefaultCategory);
        await File.WriteAllBytesAsync(defaultImagePath, [1, 2, 3]);
        var category = await SeedCategory("Breakfast", pictureUrl: ImageConstants.DefaultCategory);

        var result = await _service.DeleteCategory(category.Id);

        result.StatusCode.Should().Be(200);
        File.Exists(defaultImagePath).Should().BeTrue("the shared default image must never be deleted");
    }

    #endregion
}
