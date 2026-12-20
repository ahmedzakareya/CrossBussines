ID = 'nerve'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل الثاني والثلاثون', 'CHAPTER THIRTY-TWO', 'Chapter 32'
AR_TITLE, EN_TITLE = 'فحص وظائف الأعصاب (Sudoscan): اليدان والقدمان، والجهاز مربوط', 'The nerve function test (Sudoscan): hands and feet, with the device linked'
AR_TOC, EN_TOC = AR_TITLE, EN_TITLE
AR_RUN, EN_RUN = 'الفصل الثاني والثلاثون · فحص وظائف الأعصاب', 'Chapter 32 · The nerve function test'
AR_PATH = 'الطريق: <b>العيادات ← فحوص وظائف الأعصاب</b>'
EN_PATH = 'The way: <b>Clinics › Nerve function tests</b>'
AR = '''
  <p class="open"><span class="w">جهاز</span> Sudoscan يكشف اعتلال الأعصاب الطرفية مبكرًا، ولا سيما عند مرضى السكر. يقف المريض على لوحين ويضع كفيه على لوحين آخرين، فيقيس الجهاز في دقائق التوصيل الكهربائي للجلد في كل يد وكل قدم بوحدة الميكروسيمنز (µS). وهذا القياس يعكس سلامة أعصاب الغدد العرقية الصغيرة، وهي أول ما يتأثر في اعتلال الأعصاب السكري. ويُطلب الفحص في النظام، وتصل قراءته من الجهاز مباشرة أو تُكتب من تقريره المطبوع، ثم يوقّعها الطبيب.</p>
  <h3>الشاشة</h3>
  <p>في أعلى الشاشة عدد الفحوص التي تنتظر التوقيع، وعدد الفحوص بدرجة شديدة. وتحتهما شريط يذكّر بقاعدة الدرجات. ثم قائمة الفحوص: المنتظرة أولًا ثم الأحدث، وفيها بحث باسم المريض أو رقم ملفه أو رقم الفحص، وتصفية بالحالة وبالدرجة، وتقسيم إلى صفحات. ويبيّن كل سطر قراءتي اليدين وقراءتي القدمين (يسار ويمين) ومتوسط كل منهما ونسبة عدم التناظر بين الجانبين، ثم الدرجة، ودرجة خطر الاعتلال الذاتي للقلب إن أظهرها الجهاز، والتغير في متوسط القدمين منذ الفحص السابق للمريض.</p>
  <figure><img src="img/123-nerve-list.png" alt=""><figcaption><span class="fn">الشكل 100</span>قائمة الفحوص: فحص قرأه الجهاز وينتظر الطبيب، وتحته فحوص موقّعة بدرجاتها والتغير منذ الفحص السابق.</figcaption></figure>
  <h3>كيف تُحسب الدرجة</h3>
  <p>لا يكتب أحد الدرجة؛ يحسبها النظام من متوسط الجانبين وفق الحدود التي نشرتها الشركة المصنّعة:</p>
  <ul>
    <li><b>القدمان:</b> 70 ميكروسيمنز فأكثر طبيعي، ومن 50 إلى أقل من 70 اعتلال متوسط، ودون 50 اعتلال شديد.</li>
    <li><b>اليدان:</b> 60 فأكثر طبيعي، ومن 40 إلى أقل من 60 اعتلال متوسط، ودون 40 اعتلال شديد.</li>
  </ul>
  <p>ودرجة الفحص هي الأسوأ من درجتي اليدين والقدمين، وتُحفظ مع التقرير الموقّع. ويُحسب عدم التناظر بقسمة الفرق بين الجانبين على القراءة الأعلى.</p>
  <h3>طلب الفحص</h3>
  <p>يطلب الفحصَ الطبيبُ الذي يملك صلاحية الاستشارة، بزر <b>طلب فحص</b>. يختار المريض، ويكتب دواعي الفحص، ثم يضغط <b>إرسال الطلب</b> ويؤكد. فإن لم يكتب الدواعي رُفض الطلب وظهر السبب تحت الخانة. ويأخذ الفحص رقمًا يبدأ بـ NERV-، وهو الرقم الذي يُدخَل في الجهاز ليعود به.</p>
  <figure><img src="img/124-nerve-request.png" alt=""><figcaption><span class="fn">الشكل 101</span>نافذة طلب الفحص: المريض ودواعي الفحص.</figcaption></figure>
  <h3>ربط الجهاز</h3>
  <p>يُربط الجهاز من <b>التشخيص ← واجهات الأجهزة</b> بواجهة من نوع <b>أجهزة فحص وظائف الأعصاب</b>. وتُعطى الواجهة مفتاحًا يظهر مرة واحدة ويُحفظ في حاسوب الجهاز. فيرسل الجهاز، أو برنامج الربط في حاسوبه، نتيجة كل فحص برسالة HL7 من نوع ORU^R01 فيها رقم الفحص. ويمكن الإرسال عبر HTTPS، أو عبر منفذ MLLP يفتحه مسؤول الخادم. ويقرأ النظام من الرسالة قراءات اليدين والقدمين ودرجة خطر الاعتلال الذاتي وتعليق الجهاز. ويردّ على الجهاز بإقرار يذكر أي سطر لم يفهمه، ولا يغيّر فحصًا موقّعًا.</p>
  <figure><img src="img/125-nerve-interface.png" alt=""><figcaption><span class="fn">الشكل 102</span>شاشة واجهات الأجهزة: طريقة اتصال أجهزة فحص وظائف الأعصاب، والعنوان الذي ترسل إليه.</figcaption></figure>
  <p class="note">تختلف أسماء السطور في رسالة الجهاز من طراز إلى آخر، فيتعرّف النظام عليها بالاسم: القدم أو اليد، واليسار أو اليمين. وتُطابَق مع أول رسالة تصل من الجهاز في العيادة. وإن لم يُربط الجهاز بعدُ، تُكتب القراءات من تقريره المطبوع.</p>
  <h3>توقيع النتيجة</h3>
  <p>يضغط الطبيب <b>توقيع النتيجة</b> في سطر الفحص. فإن كان الجهاز قد أرسل القراءة وجدها معبّأة، وفوقها تنبيه بأن يطابقها مع التقرير المطبوع. ويرى تحت الخانات متوسط اليدين ومتوسط القدمين وعدم التناظر والدرجة، وتتغير مع كل رقم يكتبه أو يصححه. ثم يكتب تفسيره ويوقّع ويؤكد. والقراءات الأربع والتفسير مطلوبة، وكل قراءة بين 0 و150 ميكروسيمنز، وما خالف ذلك يظهر سببه تحت خانته. ولا تُعدَّل النتيجة بعد التوقيع.</p>
  <figure><img src="img/126-nerve-sign.png" alt=""><figcaption><span class="fn">الشكل 103</span>نافذة التوقيع وقد عبّأها الجهاز: القراءات الأربع، والمتوسطات والدرجة تحتها.</figcaption></figure>
  <p>وتظهر الفحوص الموقّعة للاستشاري في الخارج إن شورك ملف المريض معه (الفصل 31)، في تبويب <b>وظائف الأعصاب</b> من ملف المريض.</p>
  <figure><img src="img/127-nerve-portal.png" alt=""><figcaption><span class="fn">الشكل 104</span>الفحوص الموقّعة كما يراها الاستشاري في الخارج.</figcaption></figure>
  <aside class="values"><h4>القيم المستخدمة</h4><dl>
    <dt>الفحص الأول (مكتوب يدويًا)</dt><dd>اليدان 66 و64 · القدمان 72 و68 · طبيعي · خطر الاعتلال الذاتي 14%</dd>
    <dt>الفحص الثاني (من الجهاز)</dt><dd>اليدان 58 و54 · القدمان 46 و43 بعد التصحيح · شديد · 38%</dd>
    <dt>التغير</dt><dd>متوسط القدمين من 70.0 إلى 44.5</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">The</span> Sudoscan finds peripheral neuropathy early, above all in people with diabetes. The patient stands on two plates with the palms on two more, and in a few minutes the device measures the skin's electrochemical conductance in each hand and each foot, in microsiemens (µS). The measurement reflects the small nerves of the sweat glands, which are the first to suffer in diabetic neuropathy. The test is requested in the system; its reading comes straight from the device or is typed from its printout; then the doctor signs it.</p>
  <h3>The screen</h3>
  <p>At the top: how many tests wait for a signature, and how many are graded severe. Below them, a band recalls how the grade is set. Then the list of tests, waiting first, then the newest. It searches by patient name, file number or test number, filters by state and by grade, and pages. Each row gives both hands and both feet (left and right), the mean of each, the left–right asymmetry, the grade, the cardiac autonomic risk score when the device reports it, and the change in the feet since the patient’s previous test.</p>
  <figure><img src="img/en/123-nerve-list.png" alt=""><figcaption><span class="fn">Figure 100.</span>The tests: one read by the device and waiting for the doctor, signed ones below with their grades and the change since the last test.</figcaption></figure>
  <h3>How the grade is set</h3>
  <p>Nobody types the grade. The system works it out from the mean of the two sides, using the manufacturer’s published cut-offs:</p>
  <ul>
    <li><b>Feet:</b> 70 µS or more is normal, 50 to under 70 moderate dysfunction, under 50 severe dysfunction.</li>
    <li><b>Hands:</b> 60 or more is normal, 40 to under 60 moderate, under 40 severe.</li>
  </ul>
  <p>The test’s grade is the worse of the hands and the feet, and it is kept with the signed report. The asymmetry is the difference between the sides divided by the higher reading.</p>
  <h3>Requesting the test</h3>
  <p>A doctor who can consult requests it with <b>Request a test</b>: choose the patient, write the indication, press <b>Send the request</b> and confirm. Without an indication the request is refused, with the reason under the field. The test gets a number starting NERV-, which is entered on the device so the result comes back to it.</p>
  <figure><img src="img/en/124-nerve-request.png" alt=""><figcaption><span class="fn">Figure 101.</span>Requesting the test: the patient and the indication.</figcaption></figure>
  <h3>Linking the device</h3>
  <p>The device is linked in <b>Diagnostics › Machine interfaces</b> with an interface of the kind <b>Nerve function devices (Sudoscan)</b>. The interface gets a key, shown once, which is kept on the device’s computer. The device, or the link software on its computer, then sends each test’s result as an HL7 ORU^R01 message carrying the test number. It can send over HTTPS, or over an MLLP port the server administrator opens. The system reads the hand and foot readings, the autonomic risk score and the device’s comment. It answers the device with an acknowledgement that names any line it did not understand, and it never changes a signed test.</p>
  <figure><img src="img/en/125-nerve-interface.png" alt=""><figcaption><span class="fn">Figure 102.</span>The machine interfaces screen: how nerve function devices connect, and the address they send to.</figcaption></figure>
  <p class="note">The names of the lines in a device’s message vary from model to model, so the system recognises them by name: foot or hand, left or right. They are matched on the first message the clinic’s device sends. Until the device is linked, the readings are typed from its printout.</p>
  <h3>Signing the result</h3>
  <p>The doctor presses <b>Sign the result</b> on the test’s row. If the device has sent its reading, the values are already filled in, with a note to check them against the printout. Under the fields are the mean of the hands, the mean of the feet, the asymmetry and the grade, and they change with every value typed or corrected. The doctor then writes the interpretation, signs and confirms. All four readings and the interpretation are required, and each reading must be between 0 and 150 µS; anything else is refused with the reason under its field. A signed result cannot be changed.</p>
  <figure><img src="img/en/126-nerve-sign.png" alt=""><figcaption><span class="fn">Figure 103.</span>The signing window as the device filled it: the four readings, with the means and the grade below.</figcaption></figure>
  <p>Signed tests also reach the consultant abroad when the patient’s file is shared with them (Chapter 31), in the <b>Nerve function</b> tab of the patient file.</p>
  <figure><img src="img/en/127-nerve-portal.png" alt=""><figcaption><span class="fn">Figure 104.</span>The signed tests as the consultant abroad sees them.</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>First test (typed)</dt><dd>hands 66 and 64 · feet 72 and 68 · normal · autonomic risk 14%</dd>
    <dt>Second test (from the device)</dt><dd>hands 58 and 54 · feet 46 and 43 after correction · severe · 38%</dd>
    <dt>Change</dt><dd>feet mean from 70.0 to 44.5</dd>
  </dl></aside>
'''
