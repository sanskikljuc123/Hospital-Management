using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;

namespace Domain.Constants
{
    /// <summary>
    /// A patient's phone number is international text in E.164 form: "+", a country code whose first digit is 1-9,
    /// 8 to 15 digits in all, nothing else (RISK_REGISTER Q-016, R-044). The same rule is the database CHECK
    /// constraint CK_Patients_Phone and the patient form's rule (PatientForm.tsx).
    /// </summary>
    public static class PhoneNumber
    {
        /// <summary>ASCII digits only: in .NET "\d" would also accept Arabic-Indic or fullwidth digits.</summary>
        public const string E164Pattern = @"^\+[1-9][0-9]{7,14}$";

        /// <summary>"+" and 15 digits.</summary>
        public const int MaxLength = 16;

        /// <summary>One wording for an empty, missing or malformed phone, in the API and the form.</summary>
        public const string Message =
            "Enter the phone in international form: + and 8 to 15 digits, no spaces, e.g. +447700900123";

        /// <summary>
        /// The whole value matches <see cref="E164Pattern"/>, as <see cref="RegularExpressionAttribute"/> checks it:
        /// "$" alone would also accept a final line feed.
        /// </summary>
        public static bool IsValid(string? phone)
        {
            if (phone == null) return false;
            var match = Regex.Match(phone, E164Pattern);
            // Rule mutant accepted: operand removed `match.Index == 0` : the pattern starts with "^", so a match always begins at index 0
            return match.Success && match.Index == 0 && match.Length == phone.Length;
        }
    }

    /// <summary>
    /// The E.164 rule as a <see cref="RegularExpressionAttribute"/>, so the OpenAPI contract carries the pattern
    /// and the frontend contract check can enforce it (R-061). The attribute matches the whole value. Like every
    /// regular-expression attribute it accepts null and "": pair it with [Required].
    /// </summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
    public sealed class E164PhoneAttribute : RegularExpressionAttribute
    {
        public E164PhoneAttribute() : base(PhoneNumber.E164Pattern)
        {
            ErrorMessage = PhoneNumber.Message;
        }
    }
}
