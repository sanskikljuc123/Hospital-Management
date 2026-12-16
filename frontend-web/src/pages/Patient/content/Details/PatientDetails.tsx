import React from "react";
import { Patient } from "../../../../types/Patient";
import { formatArchivedAt } from "../../archivedAt";
import { patientServiceLabel } from "../../../serviceLabel";
interface PatientDetailsProps {
  patient: Patient;
}
const PatientDetails: React.FC<PatientDetailsProps> = ({ patient }) => (
  <>
    <p>
      <strong>Patient ID:</strong> {patient.id}
    </p>
    <p>
      <strong>Patient Name:</strong> {patient.firstName} {patient.lastName}
    </p>
    <p>
      <strong>Date of birth:</strong> {patient.dateOfBirth}
    </p>
    {patient.archivedAt && (
      <p>
        <strong>Archived at:</strong> {formatArchivedAt(patient.archivedAt)}
      </p>
    )}
    {/* The same text as the row: the name this patient's own data carries, so no other patient's service shows
        (Q-153 … Q-155, R-063). */}
    <p>
      <strong>Service:</strong> {patientServiceLabel(patient.serviceName)}
    </p>
  </>
);

export default PatientDetails;
