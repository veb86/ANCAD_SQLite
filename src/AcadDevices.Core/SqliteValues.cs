using System;
using System.Globalization;

namespace AcadDevices.Core
{
    internal static class SqliteValues
    {
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        internal static long Integer(object value)
        {
            if (value is bool boolean)
                return boolean ? 1L : 0L;
            if (value is string text)
            {
                if (long.TryParse(text, NumberStyles.Integer, Culture, out var parsed))
                    return parsed;
                if (bool.TryParse(text, out boolean))
                    return boolean ? 1L : 0L;
            }
            else if (IsNumber(value))
            {
                if (value is double || value is float)
                {
                    var number = Convert.ToDouble(value, Culture);
                    // double(long.MaxValue) rounds to 2^63, outside the range of SQLite INTEGER.
                    if (number >= -9223372036854775808d && number < 9223372036854775808d &&
                        Math.Truncate(number) == number)
                        return checked((long)number);
                }
                else
                {
                    var numberAsDecimal = Convert.ToDecimal(value, Culture);
                    if (decimal.Truncate(numberAsDecimal) == numberAsDecimal)
                        return checked((long)numberAsDecimal);
                }
            }
            throw new FormatException("Ожидается целое число в диапазоне SQLite INTEGER.");
        }

        internal static double Real(object value)
        {
            var number = double.NaN;
            if (value is string text)
            {
                if (!double.TryParse(text, NumberStyles.Float, Culture, out number))
                    number = double.NaN;
            }
            else if (IsNumber(value))
                number = Convert.ToDouble(value, Culture);
            if (double.IsNaN(number) || double.IsInfinity(number))
                throw new FormatException("Ожидается конечное число.");
            return number;
        }

        private static bool IsNumber(object value)
        {
            switch (Type.GetTypeCode(value.GetType()))
            {
                case TypeCode.Byte:
                case TypeCode.SByte:
                case TypeCode.UInt16:
                case TypeCode.Int16:
                case TypeCode.UInt32:
                case TypeCode.Int32:
                case TypeCode.UInt64:
                case TypeCode.Int64:
                case TypeCode.Single:
                case TypeCode.Double:
                case TypeCode.Decimal:
                    return true;
                default:
                    return false;
            }
        }
    }
}
