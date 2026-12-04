namespace LedgerCore.Application.PersonalData;

public sealed class PersonalDataForgottenException : Exception
{
    public PersonalDataForgottenException()
    {
    }

    public PersonalDataForgottenException(string message)
        : base(message)
    {
    }

    public PersonalDataForgottenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public static PersonalDataForgottenException For(Guid subjectId) =>
        new($"Personal data of {subjectId} was forgotten; its key no longer exists.");
}
