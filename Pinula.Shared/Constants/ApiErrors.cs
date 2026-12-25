namespace Pinula.Shared.Constants;


public static class ApiErrors
{
    public const string Network = "Error.Network";
    public const string Unknown = "Error.Unknown";
    public const string RateLimited = "Error.RateLimit.Exceeded";

    public static class Http
    {
        public const string BadRequest = "Error.Http.BadRequest";
        public const string Unauthorized = "Error.Http.Unauthorized";
        public const string Forbidden = "Error.Http.Forbidden";
        public const string NotFound = "Error.Http.NotFound";
        public const string TooManyRequests = "Error.Http.TooManyRequests";
        public const string Server = "Error.Http.Server";
    }

    public static class Verification
    {
        public const string CodeWrong = "Error.Verification.CodeWrong";
        public const string CodeExpired = "Error.Verification.CodeExpired";
        public const string TooManyAttempts = "Error.Verification.TooManyAttempts";
        public const string TokenInvalid = "Error.Verification.TokenInvalid";
        public const string ResendTooSoon = "Error.Verification.ResendTooSoon";
    }

    public static class Validation
    {
        public const string RequiredFields = "Error.Validation.RequiredFields";
        public const string InvalidEmail = "Error.Validation.InvalidEmail";
        public const string PasswordTooShort = "Error.Validation.PasswordTooShort";
        public const string PasswordTooLong = "Error.Validation.PasswordTooLong";
        public const string PasswordsNotMatching = "Error.Validation.PasswordsNotMatching";
        public const string CodeRequired = "Error.Validation.CodeRequired";
    }

    public static class Image
    {
        public const string TooLarge = "Error.Image.TooLarge";
        public const string UnsupportedFormat = "Error.Image.UnsupportedFormat";
        public const string Invalid = "Error.Image.Invalid";
    }

    public static class Auth
    {
        public const string PasswordResetFailed = "Error.Auth.PasswordResetFailed";
        public const string InvalidCredentials = "Error.Auth.InvalidCredentials";
        public const string EmailAlreadyRegistered = "Error.Auth.EmailAlreadyRegistered";
        public const string EmailNotRegistered = "Error.Auth.EmailNotRegistered";
    }

    public static class MealPlan
    {
        public const string NotFound = "Error.MealPlan.NotFound";
        public const string AlreadyCooked = "Error.MealPlan.AlreadyCooked";
        public const string NoUsersSelected = "Error.MealPlan.NoUsersSelected";
        public const string NoIngredientsSelected = "Error.MealPlan.NoIngredientsSelected";
        public const string IngredientNotFound = "Error.MealPlan.IngredientNotFound";
        public const string UnitNotFound = "Error.MealPlan.UnitNotFound";
        public const string RecipeNotFound = "Error.MealPlan.RecipeNotFound";
    }

    public static class Recipe
    {
        public const string NotFound = "Error.Recipe.NotFound";
        public const string InvalidData = "Error.Recipe.InvalidData";
        public const string NotOwner = "Error.Recipe.NotOwner";
        public const string CreationNotAllowed = "Error.Recipe.CreationNotAllowed";
        public const string IngredientNotFound = "Error.Recipe.IngredientNotFound";
        public const string UnitNotFound = "Error.Recipe.UnitNotFound";
    }

    public static class Comment
    {
        public const string NotFound = "Error.Comment.NotFound";
        public const string ParentNotFound = "Error.Comment.ParentNotFound";
        public const string AlreadyRated = "Error.Comment.AlreadyRated";
        public const string NotAllowed = "Error.Comment.NotAllowed";
        public const string NotOwner = "Error.Comment.NotOwner";
    }

    public static class Group
    {
        public const string AlreadyInGroup = "Error.Group.AlreadyInGroup";
        public const string NotInGroup = "Error.Group.NotInGroup";
        public const string InvalidInviteCode = "Error.Group.InvalidInviteCode";
    }

    public static class Ingredient
    {
        public const string DefaultUnitConversionMissing = "Error.Ingredient.DefaultUnitConversionMissing";
        public const string InvalidUnitConversion = "Error.Ingredient.InvalidUnitConversion";
        public const string NotFound = "Error.Ingredient.NotFound";
        public const string InvalidData = "Error.Ingredient.InvalidData";
        public const string InUse = "Error.Ingredient.InUse";
        public const string BarcodeExists = "Error.Ingredient.BarcodeExists";
        public const string BarcodeLookupFailed = "Error.Ingredient.BarcodeLookupFailed";
    }

    public static class Category
    {
        public const string NotFound = "Error.Category.NotFound";
        public const string ParentNotFound = "Error.Category.ParentNotFound";
        public const string InvalidData = "Error.Category.InvalidData";
        public const string HasSubcategories = "Error.Category.HasSubcategories";
        public const string InUse = "Error.Category.InUse";
    }

    public static class Unit
    {
        public const string NotFound = "Error.Unit.NotFound";
        public const string InvalidData = "Error.Unit.InvalidData";
        public const string CodeAlreadyExists = "Error.Unit.CodeAlreadyExists";
        public const string InUse = "Error.Unit.InUse";
    }

    public static class Inventory
    {
        public const string NotFound = "Error.Inventory.NotFound";
        public const string IngredientNotFound = "Error.Inventory.IngredientNotFound";
        public const string UnitNotFound = "Error.Inventory.UnitNotFound";
        public const string InvalidQuantity = "Error.Inventory.InvalidQuantity";
    }

    public static class Allocation
    {
        public const string NotFound = "Error.Allocation.NotFound";
        public const string InvalidQuantity = "Error.Allocation.InvalidQuantity";
        public const string InvalidTarget = "Error.Allocation.InvalidTarget";
        public const string MealNotWaiting = "Error.Allocation.MealNotWaiting";
        public const string NoFreeStock = "Error.Allocation.NoFreeStock";
        public const string StockChanged = "Error.Allocation.StockChanged";
    }

    public static class ShoppingList
    {
        public const string NotFound = "Error.ShoppingList.NotFound";
        public const string IngredientNotFound = "Error.ShoppingList.IngredientNotFound";
        public const string UnitNotFound = "Error.ShoppingList.UnitNotFound";
        public const string InvalidQuantity = "Error.ShoppingList.InvalidQuantity";
    }

    public static string FromHttpStatus(int status) => status switch
    {
        400 => Http.BadRequest,
        401 => Http.Unauthorized,
        403 => Http.Forbidden,
        404 => Http.NotFound,
        429 => Http.TooManyRequests,
        >= 500 and <= 599 => Http.Server,
        _ => Unknown
    };
}
