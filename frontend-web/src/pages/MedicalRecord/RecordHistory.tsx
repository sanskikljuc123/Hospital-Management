import React from "react";
import type { MedicalRecordRevision } from "../../types/MedicalRecord";
import { formatLocal } from "../Appointment/localTime";
import { editorLabel, formatVitals } from "./medicalRecordRules";

/**
 * Every version of a record, newest first: what changed, who changed it with their role ("Nurse Emily Carter",
 * Q-162), and when in the user's own time zone (RISK_REGISTER Q-110).
 */
const RecordHistory: React.FC<{ revisions: MedicalRecordRevision[] }> = ({ revisions }) => (
  <ol aria-label='Versions' className='medical-records--history'>
    {[...revisions]
      .sort((a, b) => b.revision - a.revision)
      .map((revision) => (
        <li key={revision.revision} aria-label={`Version ${revision.revision}`}>
          <strong>Version {revision.revision}</strong>
          {" · "}
          {revision.changedFields?.length ? `Changed: ${revision.changedFields.join(", ")}` : "Created"}
          {" · "}
          {editorLabel(revision.editedByName, revision.editedByRole) ?? revision.editedByUserName}
          {" · "}
          <time>{formatLocal(revision.editedAt)}</time>
          <dl>
            <dt>Diagnosis</dt>
            <dd>{revision.diagnosis}</dd>
            <dt>Treatment</dt>
            <dd>{revision.treatment}</dd>
            <dt>Notes</dt>
            <dd>{revision.notes}</dd>
            <dt>Vital signs</dt>
            <dd>{formatVitals(revision)}</dd>
          </dl>
        </li>
      ))}
  </ol>
);

export default RecordHistory;
