using System.Globalization;

namespace LessonRelay.Contracts;

public static class StudentNumberOrder
{
    // Compare the last contiguous digit group without converting to a bounded integer.
    public static (int Digits, string Value) Key(string number)
    {
        var end = number.Length;
        while (end > 0 && !char.IsDigit(number[end - 1])) end--;
        if (end == 0) return (int.MaxValue, "");

        var start = end - 1;
        while (start > 0 && char.IsDigit(number[start - 1])) start--;
        var digits = string.Create(end - start, (number, start), static (buffer, source) =>
        {
            for (var i = 0; i < buffer.Length; i++)
                buffer[i] = (char)('0' + CharUnicodeInfo.GetDecimalDigitValue(source.number[source.start + i]));
        }).TrimStart('0');
        return (digits.Length, digits);
    }
}
