namespace Services.MedicalRecordService
{
    /// <summary>
    /// Who writes a medical record: the doctor or the nurse linked to the caller's account, never a value from the
    /// request. A nurse writes only drafts of visits and stays in <see cref="DepartmentIds"/>, her department and the department of
    /// her active assignment (Q-158, R-144).
    /// </summary>
    public sealed record RecordEditor
    {
        private RecordEditor(int? doctorId, int? nurseId, IReadOnlyList<int> departmentIds)
        {
            DoctorId = doctorId;
            NurseId = nurseId;
            DepartmentIds = departmentIds;
        }

        public int? DoctorId { get; }
        public int? NurseId { get; }
        public IReadOnlyList<int> DepartmentIds { get; }

        public static RecordEditor Doctor(int doctorId) => new(doctorId, null, Array.Empty<int>());

        public static RecordEditor Nurse(int nurseId, IReadOnlyList<int> departmentIds) => new(null, nurseId, departmentIds);
    }
}
