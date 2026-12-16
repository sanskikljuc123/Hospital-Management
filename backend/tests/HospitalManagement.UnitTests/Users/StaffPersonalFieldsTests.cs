using Domain.Dtos;
using Domain.Entities;

namespace HospitalManagement.UnitTests.Users;

/// <summary>
/// Q-149: a nurse's birthday or home address is not stored, not accepted and not returned, so no role but Admin can
/// reach one (the rule for doctors, Q-148, holds for nurses too). A field added later fails here and needs the same
/// filtering as a doctor's (R-068, R-137).
/// </summary>
public class StaffPersonalFieldsTests
{
    private static readonly string[] PersonalFields = ["Birthday", "DateOfBirth", "Address"];

    [Theory]
    [InlineData(typeof(Nurse), false)]
    [InlineData(typeof(NurseSaveDto), false)]
    [InlineData(typeof(NurseDto), false)]
    // Positive control (rule 4): the doctor's types carry them, so the scan finds such a field.
    [InlineData(typeof(DoctorDto), true)]
    [Trait("Risk", "R-068")]
    [Trait("Scenario", "F-18.10")]
    public void NurseTypes_HaveNoBirthdayOrAddress(Type type, bool hasPersonalField)
    {
        var found = type.GetProperties().Any(p => PersonalFields.Contains(p.Name));

        Assert.Equal(hasPersonalField, found);
    }
}
