import { Alert, Button, Popconfirm, Space, Table, TableProps, Tooltip } from "antd";
import Input, { SearchProps } from "antd/es/input";
import { useEffect, useState } from "react";
import Title from "antd/es/typography/Title";
import { HiOutlineEye, HiOutlinePencilAlt, HiOutlinePlus, HiOutlineTrash } from "react-icons/hi";
import "./Doctors.scss";
import { useCatalogueActions, useSeesDoctorStaffFields } from "../../../auth/access";
import { DoctorsProps } from "./DoctorsProps";
import { Doctor } from "../../../types/Dctor";
import { departmentLabel } from "../../departmentLabel";
import { servicesLabel } from "../../serviceLabel";
import { accountLabel } from "../../accountLink";

const Doctors: React.FC<DoctorsProps> = ({
  doctors,
  status,
  departments,
  departmentsStatus,
  services,
  servicesStatus,
  handleViewDoctor,
  handleEditDoctor,
  handleDeleteDoctor,
  handleCreateDoctor,
  listError,
  handleReload,
}: DoctorsProps) => {
  // Only the actions the signed-in roles may use are shown; the API refuses the others anyway (R-067, Q-015).
  const actions = useCatalogueActions("Doctor");
  // A doctor's account is HR data, and the birthday and home address are personal: the API sends them to
  // administrators only, and the other roles get no such columns (Q-147 1, Q-148, Q-152).
  const showsStaffFields = useSeesDoctorStaffFields();
  const { Search } = Input;
  const onSearch: SearchProps["onSearch"] = (value, _e, info) => console.log(info?.source, value);

  const [tableContent, setTableContent] = useState<Doctor[]>([]);
  const [countDoctors, setcountDoctors] = useState(tableContent.length);

  useEffect(() => {
    // Keep the whole record: Edit and View receive the row, and a field dropped here would be missing from
    // the edit form and cleared by the API's PUT (e.g. departmentId). The columns decide what is shown.
    const tableContent = doctors.map((doctor) => ({ ...doctor }));
    setTableContent(tableContent);
    setcountDoctors(tableContent.length);
  }, [doctors]);

  const columns: TableProps<Doctor>["columns"] = [
    {
      title: "ID",
      dataIndex: "id",
      key: "id",
      width: 50,
    },
    {
      title: "Doctor First Name",
      dataIndex: "firstName",
      key: "firstName",
    },

    {
      title: "Phone Last name",
      dataIndex: "lastName",
      key: "lastName",
    },
    ...(showsStaffFields
      ? [
          {
            title: "Doctor birthday",
            dataIndex: "birthday",
            key: "birthday",
          },
          {
            title: "Doctor address",
            dataIndex: "address",
            key: "address",
          },
        ]
      : []),
    {
      // Every role sees the doctor's services by name, never their ids (Q-150, Q-153 … Q-156).
      title: "Services",
      key: "services",
      render: (_text: unknown, record: Doctor) => servicesLabel(record.serviceIds, services, servicesStatus),
    },
    ...(showsStaffFields
      ? [
          {
            // Whether the doctor has signed in yet, from the list itself: no call to the user API (Q-147, as Q-146 5).
            title: "Account",
            key: "account",
            render: (_text: unknown, record: Doctor) => accountLabel(record.linkedUserName),
          },
        ]
      : []),
    {
      // Every role sees each row's department by name (Q-119).
      title: "Department",
      key: "department",
      render: (_text, record) => departmentLabel(record.departmentId, departments, departmentsStatus),
    },
    {
      title: "Action",
      key: "action",
      width: 160,
      render: (_text, record) => (
        <Space size='middle'>
          {actions.view && (
            <Tooltip title='View'>
              <Button
                aria-label='View'
                onClick={() => handleViewDoctor(record)}
                className='table--action-btn'
                icon={<HiOutlineEye />}
              />
            </Tooltip>
          )}
          {actions.edit && (
            <Tooltip title='Edit'>
              <Button
                aria-label='Edit'
                onClick={() => handleEditDoctor(record)}
                className='table--action-btn'
                icon={<HiOutlinePencilAlt />}
              />
            </Tooltip>
          )}
          {actions.remove && (
            <Tooltip title='Delete'>
              <Popconfirm title='Sure to delete?' onConfirm={() => handleDeleteDoctor(record.id)}>
                <Button aria-label='Delete' className='table--action-btn' icon={<HiOutlineTrash />} />
              </Popconfirm>
            </Tooltip>
          )}
        </Space>
      ),
    },
  ];

  return (
    <div className='service-container'>
      <div className='service-container--header'>
        <Title level={4}>{listError !== undefined ? "Doctors" : <> Total Doctors number : {countDoctors}</>}</Title>
        <div className='service-container--header-actions'>
          <Search
            className='service-container--header-actions-search'
            placeholder='input search text'
            allowClear
            onSearch={onSearch}
            style={{ width: 200 }}
          />
          {actions.add && (
            <Button
              onClick={() => {
                handleCreateDoctor();
              }}
              type='primary'
              icon={<HiOutlinePlus />}
            >
              Add a new Doctor
            </Button>
          )}
        </div>
      </div>
      <div className='service-container--table'>
        {listError !== undefined ? (
          <Alert
            type='error'
            showIcon
            message='The doctors could not be loaded.'
            description={listError}
            action={<Button onClick={handleReload}>Try again</Button>}
          />
        ) : (
          <Table
            loading={status == "loading"}
            columns={columns}
            dataSource={tableContent}
            rowKey='id'
            pagination={false}
            scroll={{ y: 380 }}
          />
        )}
      </div>
    </div>
  );
};
export default Doctors;
