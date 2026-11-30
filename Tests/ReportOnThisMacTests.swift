import Foundation
import Testing
@testable import PFlow

/// Real Apple Intelligence on two fictional two-minute reports, the kind that used to run out of time
/// or be refused. Runs only when PFLOW_REAL_REPORTS is set, on a Mac with Apple Intelligence on.
/// One report at a time, as pFlow makes them: the model on this Mac answers one request at a time,
/// so reports made together wait on each other and run out of time.
@MainActor
@Suite(.serialized)
struct ReportOnThisMacTests {
    private static let enabled = ProcessInfo.processInfo.environment["PFLOW_REAL_REPORTS"] != nil

    private static let template = DictationTemplate(name: "Event fixture", title: "Event Report",
        instructions: "Write a factual report from the officer's dictation. Keep names, numbers, dates and addresses exactly. Do not add facts or advice.",
        headingStyle: .uppercase, boldHeadings: true,
        sections: [
            ReportSection(title: "Summary", instructions: "A short summary of the whole event: what happened, where and when, and how it ended.", summarize: true),
            ReportSection(title: "Involved parties", instructions: "Each person involved on its own line, in the form Name - Role - Details."),
            ReportSection(title: "Narrative", instructions: "Everything the officer said, in order.", includeFullDictation: true)
        ])

    static let longCase = "On Saturday, June 14th, 2025, at about 2:45 in the afternoon I was dispatched to 318 East Harbor Boulevard, which is the Fresh Basket grocery store, for a theft in progress. The dispatcher told me a male subject had loaded a shopping cart with 11 cases of energy drinks valued at $32 a case and was walking out without paying. When I arrived I spoke with the store manager, Tessa Lund, who told me that a loss prevention employee named Owen Pratt had followed the subject into the parking lot and asked him to come back inside. Lund said the subject pulled a black handgun from his waistband and fired one shot, striking Pratt in the left thigh. The subject then left the cart and ran north on foot toward the Bayview apartments at 540 North Cedar Street. I requested EMS and rendered aid to Pratt until medics arrived. Pratt was transported to Harbor Point Medical Center and was listed in stable condition. Officer Priya Nandan and I set up a perimeter around the apartment complex. A resident, Gloria Mendez, age 67, told us she saw a man matching the description hide behind a dumpster near building 4. At about 3:20 PM we located the subject and ordered him to show his hands. The subject, later identified as Marcus Vale, a 29 year old male from 77 Birch Lane, complied and was taken into custody without further incident. A black 9 millimeter handgun was recovered under the dumpster and placed into evidence under item number 25-4471. The 11 cases of energy drinks were returned to the store. Vale was booked into the county jail. This case has been assigned to Detective Sergeant Cole Whitlow for follow-up."

    static let refusedCase = "On Thursday, May 1st, 2025, at about 1:15 in the morning I conducted a traffic stop on a gray Chevrolet Malibu for expired registration on Highway 77 near mile marker 682. The driver, Kyle Brandt, age 24, was very nervous. I could smell a strong odor of marijuana coming from the car. During a probable cause search I located a glass pipe, a digital scale, 34 small plastic baggies, and a black zip pouch under the driver's seat. Inside the pouch were 18 grams of a white crystal substance which field tested positive for methamphetamine and 40 blue pills marked M30 which are suspected fentanyl. I also located $1,260 in cash in the glove box. The passenger, Alicia Moreno, age 22, told me she did not know about any of the drugs. Brandt was arrested for manufacture and delivery of a controlled substance and possession of drug paraphernalia. Moreno was released at the scene. All of the items were placed in evidence under case number 25-1930. The case was sent to the Narcotics unit for review."

    @Test(.enabled(if: enabled), arguments: [longCase, refusedCase])
    func aTwoMinuteReportFillsEverySection(_ text: String) async throws {
        let report = try #require(await TemplateFormatter().format(text, using: Self.template, vocabulary: []))
        #expect(!report.contains(DictationTemplate.notSortedText))
        #expect(!report.contains(Self.template.missingText), "every section was given something")
        #expect(report.hasPrefix("Event Report\n\nSUMMARY\n"))
        #expect(report.contains("\n\nINVOLVED PARTIES\n") && report.contains("\n\nNARRATIVE\n"))
        #expect(report.contains("25-"), "the case number is in the report")
    }

    static let officerTemplate = DictationTemplate(name: "Officer fixture", title: "Event Report", instructions: template.instructions,
        headingStyle: .uppercase,
        sections: [
            ReportSection(title: "Reporting officer", instructions: "The reporting officer's name, role, agency and badge number."),
            ReportSection(title: "Summary", instructions: "A short summary of the whole event: what happened, where and when, and how it ended.", summarize: true),
            ReportSection(title: "Narrative", instructions: "Everything the officer said, in order.", includeFullDictation: true)
        ])

    private static let fullTemplate = DictationTemplate(name: "Full fixture", title: "Event Report", instructions: template.instructions,
        headingStyle: .uppercase,
        sections: [
            ReportSection(title: "Reporting officer", instructions: "The reporting officer's name, role, agency and badge number."),
            ReportSection(title: "Location", instructions: "Where the event happened."),
            ReportSection(title: "Involved parties", instructions: "Each person involved on its own line, in the form Name - Role - Details."),
            ReportSection(title: "Evidence", instructions: "Each item collected, on its own line.", bullets: true),
            ReportSection(title: "Summary", instructions: "A short summary of the whole event.", summarize: true),
            ReportSection(title: "Narrative", instructions: "Everything the officer said, in order.", includeFullDictation: true)
        ])

    /// The drug case is refused all at once, so each heading is asked alone. Each must get only its
    /// own facts: 0.3.22 (61) put the whole story under a heading the dictation had nothing for.
    @Test(.enabled(if: enabled))
    func aHeadingAskedAloneGetsOnlyItsOwnFacts() async throws {
        ReasonLog.note("test: one heading at a time starts")
        let report = try #require(await TemplateFormatter().format(Self.refusedCase, using: Self.fullTemplate, vocabulary: []))
        print("per-heading report:\n\(report)\nend of report")
        let log = ReasonLog.recent
        let mark = try #require(log.lastIndex(of: "test: one heading at a time starts"))
        #expect(log[mark...].contains("template sections asked for one at a time"), "this case must go one heading at a time to test anything")
        func body(_ heading: String, _ next: String) -> String {
            report.components(separatedBy: heading + "\n").last?.components(separatedBy: "\n\n" + next).first ?? ""
        }
        for (heading, next) in [("REPORTING OFFICER", "LOCATION"), ("LOCATION", "INVOLVED PARTIES")] {
            let text = body(heading, next)
            #expect(!text.contains("nervous") && !text.contains("glove box"), "\(heading): \(text)")
        }
        #expect(!report.contains(DictationTemplate.notSortedText))
    }

    static let serviceCase = "On Tuesday, March 4th, 2025, at about 10:30 in the morning I arrived at 42 Willow Lane for a service call about a furnace that would not start. The homeowner, Grace Okafor, told me the furnace stopped working two days earlier. I found a cracked igniter and a dirty flame sensor. I replaced the igniter, part number HX-2210, and cleaned the flame sensor. My coworker, Ben Torres, brought the replacement part from the warehouse. I tested the furnace for 20 minutes and it ran normally. I told Ms. Okafor to replace the air filter every three months. The total for parts and labor was $285, and she paid by card. I closed work order 55-1873."

    static let serviceTemplate = DictationTemplate(name: "Service fixture", title: "Service Visit",
        instructions: "Write a factual record of the visit from the dictation. Keep names, numbers, dates and addresses exactly. Do not add facts or advice.",
        headingStyle: .uppercase,
        sections: [
            ReportSection(title: "Prepared by", instructions: "The name, job title and employee ID of the person who did the work."),
            ReportSection(title: "Customer", instructions: "The customer's name and address."),
            ReportSection(title: "Summary", instructions: "A short summary of the visit.", summarize: true),
            ReportSection(title: "Notes", instructions: "Everything said, in order.", includeFullDictation: true)
        ])

    /// About you is for any job: a home-repair visit names the person who did the work, never the
    /// customer or a coworker.
    @Test(.enabled(if: enabled), arguments: [true, false])
    func theWriterIsTheSpeakerInAnyJob(_ known: Bool) async throws {
        let formatter = TemplateFormatter()
        if known {
            formatter.aboutYou = { AboutYou(name: "Sam Rivera", jobTitle: "Field technician", idNumber: "Employee ID 4471", organization: "Bright Path Home Services") }
        }
        for _ in 0..<2 {
            let report = try #require(await formatter.format(Self.serviceCase, using: Self.serviceTemplate, vocabulary: []))
            let writer = try #require(report.components(separatedBy: "PREPARED BY\n").last?.components(separatedBy: "\n\nCUSTOMER").first)
            print("prepared by, \(known ? "About you filled" : "About you empty"): \(writer)")
            let customer = report.components(separatedBy: "CUSTOMER\n").last?.components(separatedBy: "\n\nSUMMARY").first ?? ""
            #expect(customer.contains("Okafor"), "\(customer)")
            if known {
                for other in ["Okafor", "Torres"] { #expect(!writer.contains(other), "\(writer)") }
                #expect(writer.contains("Sam Rivera"), "\(writer)")
                #expect(!report.contains(DictationTemplate.notSortedText))
            }
            // About you empty asks exactly what 0.3.22 (61) asked: the writer's line is whatever the model makes of it.
        }
    }

    /// The template most people start with, with About you filled in: every section still sorted, and
    /// no request wording in the report (one note tried made the model hand back its own instructions).
    @Test(.enabled(if: enabled))
    func generalNotesStillWorkWithAboutYou() async throws {
        let formatter = TemplateFormatter()
        formatter.aboutYou = { AboutYou(name: "Sam Rivera", jobTitle: "Field technician", idNumber: "Employee ID 4471", organization: "Bright Path Home Services",
                                        howReportsRead: "Past tense. Short sentences.") }
        let report = try #require(await formatter.format(Self.serviceCase, using: .general, vocabulary: []))
        print("general notes with About you:\n\(report)\nend of report")
        #expect(!report.contains(DictationTemplate.notSortedText))
        for echo in ["Body for", "Retain", "Template instructions", "The speaker"] { #expect(!report.contains(echo), "\(echo)") }
    }

    /// Neither case says the officer's name, and both name other people. Before About you, 7 reports
    /// in 12 named one of them as the reporting officer, twice the suspect.
    @Test(.enabled(if: enabled), arguments: [true, false], [longCase, refusedCase])
    func theReportingOfficerIsTheSpeaker(_ known: Bool, _ text: String) async throws {
        let formatter = TemplateFormatter()
        if known {
            formatter.aboutYou = { AboutYou(name: "Officer Dana Brooks", jobTitle: "Patrol officer", idNumber: "Badge 3318", organization: "Bayside Police Department") }
        }
        for _ in 0..<2 {
            let report = try #require(await formatter.format(text, using: Self.officerTemplate, vocabulary: []))
            let officer = try #require(report.components(separatedBy: "REPORTING OFFICER\n").last?.components(separatedBy: "\n\nSUMMARY").first)
            print("officer section, \(known ? "About you filled" : "About you empty"): \(officer)")
            let summary = report.components(separatedBy: "SUMMARY\n").last?.components(separatedBy: "\n\nNARRATIVE").first ?? ""
            #expect(!summary.isEmpty && summary != DictationTemplate.notSortedText, "\(summary)")
            if known {
                for other in ["Nandan", "Vale", "Whitlow", "Lund", "Pratt", "Mendez", "Brandt", "Moreno"] { #expect(!officer.contains(other), "\(officer)") }
                #expect(officer.contains("Brooks"), "\(officer)")
                #expect(!report.contains(DictationTemplate.notSortedText))
            }
        }
    }
}
