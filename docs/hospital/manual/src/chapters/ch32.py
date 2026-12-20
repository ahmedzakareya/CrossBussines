ID = 'extconsult'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الحادي والثلاثون', 'CHAPTER THIRTY-ONE', 'Chapter 31'
AR_TITLE, EN_TITLE = 'الاستشاريون من الخارج: طبيب في بلد آخر يقرأ ملف المريض', 'External consultants: a doctor abroad reads the patient file'
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل الحادي والثلاثون · الاستشاريون من الخارج', 'Chapter 31 · External consultants'
AR_PATH = 'الطريق: <b>العيادات ← الاستشاريون من الخارج</b>، وللاستشاري صفحة دخوله الخاصة'
EN_PATH = 'The way: <b>Clinics › External consultants</b>; the consultant has a sign-in page of their own'
AR = '''
  <p class="open"><span class="w">قد</span> يحتاج الطبيب المعالج إلى رأي طبيب في بلد آخر، كاستشاري قلب في ألمانيا يقرأ قراءات مريض في الكويت. وتتيح هذه الشاشة ذلك بثلاثة شروط: موافقة المريض أو من ينوب عنه، ومدة محددة، والقراءة فقط. فلا يعدّل الاستشاري شيئًا في الملف ولا ينسخ منه شيئًا خارج المستشفى، ويُسجَّل كل فتح للملف، وتنتهي الإتاحة من تلقاء نفسها أو حين ينهيها الطبيب. وتعمل الشاشة في المستشفى كله، في الأقسام والعيادات وعيادة الأسنان.</p>
  <h3>الشاشة وتبويباتها</h3>
  <p>في أعلى الشاشة شريط يذكّر بالشروط، وبجانبه ما تحاسب به الاستشارة. وتحته ثلاثة تبويبات: <b>المرضى المشاركون</b>، و<b>الآراء</b>، و<b>الاستشاريون</b>. ويبيّن كل سطر في المرضى المشاركين المريضَ والاستشاريَّ والسؤالَ ومن طلبه ومن وافق، ثم مدة الإتاحة وحالتها، وعدد مرات القراءة وآخرها، وعدد الآراء. وفي القائمة بحث باسم المريض أو رقم ملفه أو اسم الاستشاري، وتصفية بالحالة، وتقسيم إلى صفحات.</p>
  <figure><img src="img/113-ext-shared.png" alt=""><figcaption><span class="fn">الشكل 90</span>المرضى المشاركون: إتاحة سارية لمدة سبعة أيام، قُرئت مرتين وجاء فيها رأي واحد.</figcaption></figure>
  <h3>إضافة استشاري وإنشاء دخوله</h3>
  <p>يضيف الاستشاريَّ من يملك صلاحية إدارة المستشفى، من تبويب <b>الاستشاريون</b> بزر <b>إضافة استشاري</b>. ويُكتب الاسم بالعربية والإنجليزية، والتخصص، والمستشفى الذي يعمل فيه، وبلده، ورقم ترخيصه، وبريده، وأجره الخاص إن كان له أجر يختلف عن أجر المستشفى. ثم يُكتب اسم دخوله وكلمة مروره. وتخضع كلمة المرور لقاعدة المستشفى: خمسة عشر حرفًا على الأقل، وتصلح لذلك عبارة من عدة كلمات. فإن قصرت ظهر السبب بالأحمر تحت الخانة. ويمكن إيقاف الاستشاري في أي وقت، فلا يدخل بعد ذلك.</p>
  <figure><img src="img/115-ext-consultants.png" alt=""><figcaption><span class="fn">الشكل 91</span>تبويب الاستشاريين: البلد والمستشفى، واسم الدخول، والأجر، وعدد المرضى المشاركين الآن.</figcaption></figure>
  <figure><img src="img/116-ext-add-consultant.png" alt=""><figcaption><span class="fn">الشكل 92</span>نافذة إضافة استشاري، وتحت كلمة المرور قاعدتها.</figcaption></figure>
  <h3>قواعد الأجر والإتاحة</h3>
  <p>زر <b>قواعد الأجر والإتاحة</b> يحدد ثلاثة أمور: هل الاستشارة من الخارج مدفوعة، وما أجرها إن لم يكن للاستشاري أجر خاص، وما أطول مدة تُتاح فيها الملفات. ولا يُحفظ أي تغيير إلا بسبب مكتوب، ويُسجَّل في سجل الأمان مع اسم من غيّره. ويُحفظ الأجر على كل مشاركة يوم تُنشأ، فلا يتغير أجر مشاركة قديمة إذا تغيّرت القواعد بعدها.</p>
  <figure><img src="img/117-ext-rules.png" alt=""><figcaption><span class="fn">الشكل 93</span>قواعد الأجر والإتاحة: مدفوعة بخمسة وعشرين، وأطول إتاحة أربعة عشر يومًا، والسبب مطلوب.</figcaption></figure>
  <h3>مشاركة مريض مع استشاري</h3>
  <p>يشارك المريضَ الطبيبُ الذي يملك صلاحية الاستشارة، بزر <b>مشاركة مريض</b>. ويختار الاستشاريَّ والمريضَ، ويكتب سؤاله للاستشاري، ومدة الإتاحة بالأيام في حدود القواعد، واسمَ من أعطى الموافقة وصفته (المريض نفسه، أو أحد الوالدين، أو الوصي، أو الزوج، أو أحد الأبناء). ثم يعلّم مربع الموافقة، ويضغط <b>مشاركة الملف</b> ويؤكد. فإن لم يُعلَّم المربع رُفضت المشاركة وظهر السبب تحته. ويظهر في النافذة الأجر الذي سيُحسب لهذه الاستشارة.</p>
  <p>فشارك الطبيب ملف خالد عبدالرحمن (MRN-100003) مع د. كلاوس فيبر، استشاري القلب في برلين، لمدة سبعة أيام، بموافقة المريض نفسه، وسأله: هل ينصح بقسطرة تشخيصية الآن أم بالمتابعة الدوائية؟</p>
  <figure><img src="img/114-ext-share-form.png" alt=""><figcaption><span class="fn">الشكل 94</span>نافذة المشاركة: الاستشاري والمريض والسؤال والمدة والموافقة، وتحتها الأجر.</figcaption></figure>
  <p class="note">لإنهاء الإتاحة قبل موعدها يُضغط زر القفل في سطرها ويُكتب السبب. فيتوقف دخول الاستشاري إلى الملف في الحال، ويبقى السطر في القائمة شاهدًا بما جرى.</p>
  <h3>ما يراه الاستشاري</h3>
  <p>يدخل الاستشاري من صفحة الاستشاريين، وعنوانها يظهر بزر <b>صفحة دخول الاستشاريين</b> في أعلى الشاشة، ويُرسل إليه. فإن أخطأ كلمة المرور رُفض، وإن تكرر الخطأ أُقفل حسابه مدة كما يُقفل دخول المرضى. وبعد الدخول يرى المرضى الذين شوركوا معه فقط، وما بقي من مدة كل إتاحة.</p>
  <figure><img src="img/119-ext-portal-login.png" alt=""><figcaption><span class="fn">الشكل 95</span>صفحة دخول الاستشاري.</figcaption></figure>
  <figure><img src="img/120-ext-portal-home.png" alt=""><figcaption><span class="fn">الشكل 96</span>الصفحة الأولى للاستشاري: المرضى الذين شوركوا معه.</figcaption></figure>
  <p>وفي ملف المريض يقرأ السؤال، ثم الأساسيات (فصيلة الدم والحساسية)، ثم أربعة تبويبات: <b>العلامات الحيوية</b> مع درجة الإنذار المبكر NEWS2، و<b>الزيارات</b> الموقّعة بتشخيصاتها وأدويتها، و<b>النتائج</b> المعتمدة من المختبر، و<b>أشعة</b> بتقاريرها الموقّعة، وتبويبًا خامسًا هو <b>وظائف الأعصاب</b> إن كان للمريض فحوص موقّعة (الفصل 32). ولا يرى ما لم يُعتمد بعد. وإن انتهت الإتاحة أو أُنهيت لم يُفتح الملف.</p>
  <figure><img src="img/121-ext-portal-record.png" alt=""><figcaption><span class="fn">الشكل 97</span>ملف المريض كما يراه الاستشاري: العلامات الحيوية، والسؤال، والأساسيات.</figcaption></figure>
  <p>ويكتب الاستشاري رأيه في خانة <b>رأيك</b> ويرسله بعد التأكيد. فإن كان الرأي قصيرًا جدًا رُفض وظهر السبب تحته.</p>
  <figure><img src="img/122-ext-portal-opinion.png" alt=""><figcaption><span class="fn">الشكل 98</span>رأي الاستشاري بعد إرساله، وعليه قرار الطبيب وملاحظته.</figcaption></figure>
  <h3>الرأي يعود إلى الطبيب</h3>
  <p>يصل الرأي إلى تبويب <b>الآراء</b> بحالة <b>بانتظار الطبيب</b>. ويضغط الطبيب <b>قرّر</b> فيقرأ الرأي، ثم يقبله أو يرفضه. والملاحظة اختيارية عند القبول، ومطلوبة عند الرفض، فإن رفض دون ملاحظة ظهر السبب تحت الخانة. ويرى الاستشاري القرار والملاحظة تحت رأيه.</p>
  <figure><img src="img/118-ext-opinions.png" alt=""><figcaption><span class="fn">الشكل 99</span>تبويب الآراء: رأي مقبول، وتحته ملاحظة الطبيب واسمه.</figcaption></figure>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>الاستشاري</dt><dd>د. كلاوس فيبر · أمراض القلب · مستشفى شاريتيه، برلين · الدخول dr.weber</dd>
    <dt>القواعد</dt><dd>مدفوعة · الأجر العام 25 · أجره الخاص 45 · أطول إتاحة 14 يومًا</dd>
    <dt>المشاركة</dt><dd>خالد عبدالرحمن MRN-100003 · سبعة أيام · بموافقة المريض نفسه</dd>
    <dt>الرأي</dt><dd>لا قسطرة عاجلة الآن؛ إعادة التروبونين بعد ست ساعات، واختبار جهد خلال أسبوعين · مقبول</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">A</span> treating doctor sometimes needs the opinion of a doctor in another country, such as a cardiologist in Germany reading the readings of a patient in Kuwait. This screen allows it on three conditions: the consent of the patient or of the person acting for them, a set length of time, and reading only. The consultant changes nothing in the file and copies nothing out of the hospital; every opening of the file is logged; and the access ends by itself, or when the doctor ends it. The screen works across the whole hospital: the wards, the clinics and the dental clinic.</p>
  <h3>The screen and its tabs</h3>
  <p>At the top, a band recalls the conditions and, beside it, how a consultation is charged. Below it are three tabs: <b>Shared patients</b>, <b>Opinions</b> and <b>Consultants</b>. Each row of the shared patients gives the patient, the consultant, the question, who asked and who consented, then the access window and its state, how many times the file was read and when last, and how many opinions came back. The list searches by patient name, file number or consultant, filters by state, and pages.</p>
  <figure><img src="img/en/113-ext-shared.png" alt=""><figcaption><span class="fn">Figure 90.</span>Shared patients: a seven-day access, read twice, with one opinion back.</figcaption></figure>
  <h3>Adding a consultant and their sign-in</h3>
  <p>A consultant is added by someone who can manage the hospital, from the <b>Consultants</b> tab with <b>Add a consultant</b>. Give the name in Arabic and English, the specialty, the hospital they work at, their country, their licence number, their e-mail, and their own fee if it differs from the hospital's. Then give their sign-in name and password. The password follows the hospital's rule: at least fifteen characters, for which a phrase of several words works well. A shorter one is refused, with the reason in red under the field. A consultant can be stopped at any time, and can no longer sign in.</p>
  <figure><img src="img/en/115-ext-consultants.png" alt=""><figcaption><span class="fn">Figure 91.</span>The consultants tab: country and hospital, sign-in, fee, and how many patients are shared now.</figcaption></figure>
  <figure><img src="img/en/116-ext-add-consultant.png" alt=""><figcaption><span class="fn">Figure 92.</span>The add-a-consultant window, with the password rule under the password.</figcaption></figure>
  <h3>Fee and access rules</h3>
  <p>The <b>Fee and access rules</b> button sets three things: whether a consultation from abroad is paid, its fee when the consultant has no fee of their own, and the longest time a file may be open to a consultant. No change is saved without a written reason, and each change goes into the security log with the name of whoever made it. The fee is stored on each share when it is made, so an old share's fee does not move when the rules change later.</p>
  <figure><img src="img/en/117-ext-rules.png" alt=""><figcaption><span class="fn">Figure 93.</span>Fee and access rules: paid at 25, at most fourteen days, a reason required.</figcaption></figure>
  <h3>Sharing a patient with a consultant</h3>
  <p>A patient is shared by a doctor who can consult, with <b>Share a patient</b>. Choose the consultant and the patient, write the question, give the access window in days within the rules, and the name of whoever consented and how they relate to the patient (the patient, a parent, the guardian, the spouse, or a son or daughter). Tick the consent box, press <b>Share the file</b> and confirm. Without the tick the share is refused, with the reason under the box. The window also shows the fee this consultation will carry.</p>
  <p>Here the doctor shared the file of Khaled Abdelrahman (MRN-100003) with Dr. Klaus Weber, a cardiologist in Berlin, for seven days, with the patient’s own consent, and asked: a diagnostic catheterisation now, or medical follow-up?</p>
  <figure><img src="img/en/114-ext-share-form.png" alt=""><figcaption><span class="fn">Figure 94.</span>The share window: consultant, patient, question, window and consent, with the fee below.</figcaption></figure>
  <p class="note">To end an access early, press the lock on its row and give the reason. The consultant loses the file at once, and the row stays in the list as the record of what happened.</p>
  <h3>What the consultant sees</h3>
  <p>The consultant signs in on the consultants’ page. Its address is shown by the <b>Consultant sign-in page</b> button at the top of the screen, and is sent to them. A wrong password is refused, and repeated failures lock the account for a while, as the patient portal does. Once in, the consultant sees only the patients shared with them, and how long each access still runs.</p>
  <figure><img src="img/en/119-ext-portal-login.png" alt=""><figcaption><span class="fn">Figure 95.</span>The consultant’s sign-in page.</figcaption></figure>
  <figure><img src="img/en/120-ext-portal-home.png" alt=""><figcaption><span class="fn">Figure 96.</span>The consultant’s home page: the patients shared with them.</figcaption></figure>
  <p>In the patient file they read the question, then the essentials (blood group and allergies), then four tabs: <b>Vital signs</b> with the NEWS2 early-warning score, signed <b>Visits</b> with their diagnoses and medicines, verified lab <b>Results</b>, and <b>Imaging</b> with its signed reports, plus a fifth tab, <b>Nerve function</b>, when the patient has signed nerve function tests (Chapter 32). Nothing unverified is shown. Once the access has run out or been ended, the file does not open.</p>
  <figure><img src="img/en/121-ext-portal-record.png" alt=""><figcaption><span class="fn">Figure 97.</span>The patient file as the consultant sees it: vital signs, the question and the essentials.</figcaption></figure>
  <p>The consultant writes their opinion in <b>Your opinion</b> and sends it after confirming. An opinion that is too short is refused, with the reason under it.</p>
  <figure><img src="img/en/122-ext-portal-opinion.png" alt=""><figcaption><span class="fn">Figure 98.</span>The consultant’s opinion once sent, with the doctor’s decision and note on it.</figcaption></figure>
  <h3>The opinion comes back to the doctor</h3>
  <p>The opinion arrives in the <b>Opinions</b> tab as <b>Waiting for the doctor</b>. The doctor presses <b>Decide</b>, reads it, and accepts or declines it. A note is optional when accepting and required when declining; declining without one shows the reason under the field. The consultant sees the decision and the note under their opinion.</p>
  <figure><img src="img/en/118-ext-opinions.png" alt=""><figcaption><span class="fn">Figure 99.</span>The opinions tab: an accepted opinion, with the doctor’s note and name.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Consultant</dt><dd>Dr. Klaus Weber · cardiology · Charité, Berlin · sign-in dr.weber</dd>
    <dt>Rules</dt><dd>paid · hospital fee 25 · own fee 45 · at most 14 days</dd>
    <dt>Share</dt><dd>Khaled Abdelrahman MRN-100003 · seven days · the patient’s own consent</dd>
    <dt>Opinion</dt><dd>no urgent catheterisation; repeat troponin in six hours, stress test within two weeks · accepted</dd>
  </dl></aside>
'''
