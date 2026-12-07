namespace Worker.Infrastructure.Errors;

public class ErrorClassifier
{
    public bool IsFinal(Exception exception) =>
        exception is ImageProcessingException
        || exception is FormatException
        || exception is ArgumentException
        || exception is NotSupportedException;
    
    public bool IsTransient(Exception exception) => !IsFinal(exception);
}