# Local Director and SA-04 sources

This review branch starts from develop at a258e87. The root contains the Director integration delta and the 9A.11 and 9A.12 guarded migration sources. Preserve .gitattributes to retain hash-sensitive bytes. The root publication manifest describes the earlier release. The review manifest covers this branch's changes.

The local runtime was assembled from multiple builds. The source trees in installed, authority and counseling are the exact compiler inputs identified by build-inputs.json. They are separate build roots. The installed directory contains the gateway sources. The other two contain the protected services. Never substitute the root gateway for the protected services or combine the projects by copying files over one another.

Database/Migrations/SA-01 through SA-04 and implementation/CL-ERP-API/Auth/SuperadminFoundation.cs come from local candidate 00043ae4ae72d051e6d3aaebb55f689791d965ab. These are isolated development packages. No migration is authorized by a checkout. Do not add the pilot to automatic migration discovery or deployment. The original verification scripts depend on the guarded local workspace, fixture catalogs, toolchain and browser harness. No credentials, certificates, databases, compiled binaries or browser profiles are supplied.

To reproduce the SA-04 API compilation in an empty local verification directory on Windows, copy the four SA migration directories to SA-04/API/Database/Migrations and the foundation source to SA-04/API/implementation/CL-ERP-API/Auth. Copy catalog.json and build-inputs.json to SA-00. Copy the contents of authority to DirectorPhase2/Dashboard4900/DirectorPassword/authority. Run python -B SA-04/API/Database/Migrations/SA-04/build.py using the existing local dependencies. This compiles without applying SQL.

The paired ERP branch is feature/frontend/director-sa04 in Counselor_side. The optional overlay is under pilot/SA-04 there. The public Student review branch feature/frontend/accepted-guidance-sa04 contains the previously accepted Guidance changes only. Review these together before any integration.
